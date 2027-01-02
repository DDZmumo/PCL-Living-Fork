#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Local per-user ModernOnly install, upgrade and rollback. Python 3.10+, no downloads."""
import argparse
import contextlib
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import unicodedata
import zipfile

PRODUCT = "org.pcllf.ModernPreview"
APP = "PCL Living Fork Preview.app"
STATE = ".pcllf-preview.json"
PENDING = ".pcllf-pending.json"
ENTRIES = {"linux-x64": "PCLLF.Linux", "win-x64": "PCLLF.Desktop.Windows.exe",
           "osx-arm64": "Contents/MacOS/PCLLF.Desktop.MacOS"}
DIGEST = re.compile("[0-9a-f]{64}")
MAX_SIZE = 2 * 1024**3


def target():
    pair = (sys.platform, platform.machine().lower())
    targets = {("linux", "x86_64"): "linux-x64", ("win32", "amd64"): "win-x64",
               ("win32", "x86_64"): "win-x64", ("darwin", "arm64"): "osx-arm64"}
    if pair not in targets:
        raise ValueError("仅支持 Windows x64、Linux x64 和 macOS arm64。")
    return targets[pair]


def xdg_data():
    path = Path(os.environ.get("XDG_DATA_HOME", ""))
    return path if path.is_absolute() else Path.home() / ".local/share"


def default_root(rid):
    if rid == "osx-arm64":
        return Path.home() / "Applications/PCLLF Preview"
    if rid == "win-x64":
        return Path(os.environ["LOCALAPPDATA"]) / "PCLLF/PreviewApp"
    return xdg_data() / "pcllf-preview-app"


def linked(path):
    if path.is_symlink():
        return True
    return path.exists() and bool(getattr(path.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def digest(file):
    h = hashlib.sha256()
    with file.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def atomic(path, content):
    if linked(path):
        raise ValueError("安装记录不能是链接。")
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as temp:
        stage = Path(temp.name)
        try:
            temp.write(content)
            temp.flush()
            os.fsync(temp.fileno())
        except BaseException:
            temp.close()
            stage.unlink(missing_ok=True)
            raise
    try:
        os.replace(stage, path)
    finally:
        stage.unlink(missing_ok=True)


def save(path, value):
    atomic(path, (json.dumps(value, indent=2) + "\n").encode())


@contextlib.contextmanager
def exclusive(root):
    if linked(root) or not root.is_absolute():
        raise ValueError("请选择独立的绝对安装路径，不能使用链接。")
    root.mkdir(mode=0o700, parents=True, exist_ok=True)
    lock = root / ".pcllf-install.lock"
    if linked(lock) or linked(root / STATE) or linked(root / PENDING):
        raise ValueError("拒绝通过链接读写安装记录。")
    if not (root / STATE).exists() and any(item != lock for item in root.iterdir()):
        raise ValueError("此目录不属于预览安装器，请选择空目录。")
    with contextlib.ExitStack() as resources:
        try:
            lease = resources.enter_context(lock.open("a+b"))
            if os.name == "nt":
                import msvcrt
                lease.seek(0)
                msvcrt.locking(lease.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(lease.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except (BlockingIOError, PermissionError) as error:
            raise PermissionError("程序目录正被使用或无法写入。请退出所有预览进程，并检查目录权限。") from error
        yield


def inspect_tree(folder, rid, receipt=None):
    manifest_path = folder / Path(ENTRIES[rid]).parent / "preview.json"
    if not folder.is_dir() or linked(folder) or not manifest_path.is_file() or linked(manifest_path):
        raise ValueError("找不到预览安装清单。")
    if manifest_path.stat().st_size > 4 * 1024**2:
        raise ValueError("安装清单过大。")
    proof = digest(manifest_path)
    if receipt is not None and proof != receipt:
        raise ValueError("安装清单已改变，请保留目录并重新安装。")
    info = json.loads(manifest_path.read_bytes())
    modes = {"linux-x64": ["standalone"], "win-x64": ["standalone", "framework"], "osx-arm64": ["app"]}
    if (info.get("product") != PRODUCT or info.get("rid") != rid or info.get("channel") != "preview"
            or info.get("mode") not in modes[rid]):
        raise ValueError("包类型、平台或发行通道不匹配。")
    expected = info.get("files")
    if not isinstance(expected, dict) or ENTRIES[rid] not in expected:
        raise ValueError("安装清单缺少程序入口。")
    directories = {parent for name in expected for parent in Path(name).parents}
    present = set()
    for path in folder.rglob("*"):
        if linked(path):
            raise ValueError("程序目录包含链接，请先核对内容。")
        if path.is_dir() and path.relative_to(folder) not in directories:
            raise ValueError("发现未登记的子目录，请先移出个人数据。")
        if path.is_dir() or path == manifest_path:
            continue
        name = path.relative_to(folder).as_posix()
        if not path.is_file() or name not in expected or digest(path) != expected[name]:
            raise ValueError(f"程序文件新增或已变更，保留原目录。请检查 {name}")
        present.add(name)
    if present != expected.keys():
        raise ValueError("程序文件不完整。")
    if rid != "win-x64" and not os.access(folder / ENTRIES[rid], os.X_OK):
        raise ValueError("程序入口没有执行权限。")
    return proof


def extract(archive, checksum, directory, rid):
    prefix = APP if rid == "osx-arm64" else "PCLLF"
    seen = set()
    total = 0

    def write(name, length, source):
        nonlocal total
        parts = name.split("/")
        canonical = unicodedata.normalize("NFC", name).casefold()
        if (len(parts) < 2 or parts[0] != prefix or "\\" in name or ":" in name or canonical in seen
                or any(not p or p in (".", "..") or p.rstrip(". ") != p or not p.isprintable() for p in parts)):
            raise ValueError("压缩包内含无效路径或重复文件。")
        seen.add(canonical)
        total += length
        if length < 0 or total > MAX_SIZE or len(seen) > 16384:
            raise ValueError("压缩包超出大小限制。")
        dest = directory.joinpath(*parts[1:])
        dest.parent.mkdir(parents=True, exist_ok=True)
        with dest.open("xb") as output:
            shutil.copyfileobj(source, output)
        if dest.stat().st_size != length:
            raise ValueError("解压长度不符。")
        relative = "/".join(parts[1:])
        runnable = {ENTRIES[rid], (Path(ENTRIES[rid]).parent / "createdump").as_posix()}
        if os.name != "nt":
            dest.chmod(0o755 if relative in runnable else 0o644)

    # Hash and extract the same protected snapshot, even on a removable drive.
    with tempfile.TemporaryFile(dir=directory.parent) as snapshot:
        sha = hashlib.sha256()
        with archive.open("rb") as source:
            for data in iter(lambda: source.read(1024 * 1024), b""):
                if snapshot.tell() + len(data) > MAX_SIZE:
                    raise ValueError("压缩包过大。")
                sha.update(data)
                snapshot.write(data)
        if sha.hexdigest() != checksum:
            raise ValueError("压缩包 SHA-256 不匹配。")
        snapshot.seek(0)
        if rid == "win-x64":
            with zipfile.ZipFile(snapshot) as package:
                for entry in package.infolist():
                    if entry.is_dir() or stat.S_IFMT(entry.external_attr >> 16) not in (0, stat.S_IFREG):
                        raise ValueError("压缩包只能包含普通文件。")
                    with package.open(entry) as stream:
                        write(entry.filename, entry.file_size, stream)
        else:
            with tarfile.open(fileobj=snapshot, mode="r|gz") as package:
                for entry in package:
                    if not entry.isfile() or entry.issparse():
                        raise ValueError("压缩包只能包含普通文件。")
                    with package.extractfile(entry) as stream:
                        write(entry.name, entry.size, stream)
    proof = inspect_tree(directory, rid)
    if sys.platform == "darwin" and rid == "osx-arm64":
        # Python's tar reader does not inherit the download's quarantine marker.
        # Keep it on the local bundle and embedded executables for Gatekeeper.
        tool = "/usr/bin/xattr"
        attribute = "com.apple.quarantine"
        try:
            attrs = subprocess.check_output([tool, archive.absolute()]).splitlines()
            if attribute.encode() in attrs:
                value = subprocess.check_output([tool, "-px", attribute, archive.absolute()])
                subprocess.run([tool, "-wrx", attribute, bytes.fromhex(value.decode("ascii")).hex(),
                                directory.absolute()], check=True)
        except subprocess.CalledProcessError as error:
            raise ValueError("无法保留 macOS 下载隔离标记，请检查文件权限。") from error
    return proof


class Installation:
    def __init__(self, root, rid):
        self.root, self.rid = root, rid
        self.current = root / (APP if rid == "osx-arm64" else "current")
        self.versions = root / "versions"
        self.state_path, self.pending = root / STATE, root / PENDING
        if linked(self.versions) or linked(self.current):
            raise ValueError("安装目录不能是链接。")
        if not self.state_path.exists():
            save(self.state_path, dict(product=PRODUCT, rid=rid, active=None, previous=None, receipts={}))
        self.state = json.loads(self.state_path.read_bytes())
        if self.state.get("product") != PRODUCT or self.state.get("rid") != rid:
            raise ValueError("已有安装属于其他产品或架构。")
        self.receipts = self.state["receipts"]
        if not isinstance(self.receipts, dict) or any(not DIGEST.fullmatch(key) or not DIGEST.fullmatch(value)
                                                      for key, value in self.receipts.items()):
            raise ValueError("安装记录无效。")
        self.versions.mkdir(exist_ok=True)
        self.recover()
        for field in ("active", "previous"):
            version = self.state[field]
            if version is not None and version not in self.receipts:
                raise ValueError("找不到已登记的版本。")
        if self.current.exists() != bool(self.state["active"]):
            raise ValueError("当前版本与安装记录不符，请保留原目录并检查存储设备。")

    def recover(self):
        # The state file is the commit point. Before it changes, restore the
        # previous executable even after a power loss between the two renames.
        if not self.pending.exists():
            return
        tx = json.loads(self.pending.read_bytes())
        old, new = tx["old"], tx["new"]
        if new not in self.receipts or (old is not None and old not in self.receipts):
            raise ValueError("未完成的切换记录无效。")
        if self.state["active"] == old:
            incoming = self.versions / new
            if not incoming.exists() and self.current.exists():
                self.current.rename(incoming)
            if old and not self.current.exists():
                if linked(self.versions / old):
                    raise ValueError("旧版本目录已变化。")
                (self.versions / old).rename(self.current)
        elif self.state["active"] != new:
            raise ValueError("无法恢复未知的安装事务。")
        self.pending.unlink()

    def activate(self, version):
        old = self.state["active"]
        if not version or version not in self.receipts:
            raise ValueError("没有可回退的版本。")
        if old == version:
            self.verify()
            return
        if old:
            self.verify()
        incoming = self.versions / version
        inspect_tree(incoming, self.rid, self.receipts[version])
        if old and ((self.versions / old).exists() or linked(self.versions / old)):
            raise ValueError("备份位置已被占用。")
        save(self.pending, dict(old=old, new=version))
        try:
            if old:
                self.current.rename(self.versions / old)
            incoming.rename(self.current)
            updated = dict(self.state, active=version, previous=old)
            save(self.state_path, updated)
            self.state = updated
        except BaseException:
            self.state = json.loads(self.state_path.read_bytes())
            self.recover()
            raise
        self.pending.unlink()

    def install(self, archive, checksum):
        if not DIGEST.fullmatch(checksum):
            raise ValueError("请提供可信来源的 64 位 SHA-256。")
        if checksum not in self.receipts:
            with tempfile.TemporaryDirectory(dir=self.root) as temp:
                stage = Path(temp) / "program"
                stage.mkdir()
                proof = extract(archive, checksum, stage, self.rid)
                destination = self.versions / checksum
                if destination.exists() or linked(destination):
                    raise ValueError("待安装版本的目录已被占用。")
                stage.rename(destination)
                self.receipts[checksum] = proof
                try:
                    save(self.state_path, self.state)
                except BaseException:
                    stage.parent.mkdir(exist_ok=True)
                    destination.rename(stage)
                    del self.receipts[checksum]
                    raise
        elif digest(archive) != checksum:
            raise ValueError("压缩包 SHA-256 不匹配。")
        self.activate(checksum)

    def verify(self):
        active = self.state["active"]
        if not active:
            raise ValueError("没有已安装的版本。")
        inspect_tree(self.current, self.rid, self.receipts[active])

    def uninstall(self):
        # Verify every owned tree before removing any. Never remove unknown user
        # files, game directories, configuration, caches or credential stores.
        if {p.name for p in self.versions.iterdir()} != set(self.receipts) - {self.state["active"]}:
            raise ValueError("历史版本目录包含未登记的内容或缺少备份，已保留程序。")
        owned = []
        for version, receipt in self.receipts.items():
            folder = self.current if version == self.state["active"] else self.versions / version
            inspect_tree(folder, self.rid, receipt)
            owned.append(folder)
        self.integrate(remove=True)
        for folder in owned:
            shutil.rmtree(folder)
        self.versions.rmdir()
        self.state_path.unlink()

    def integrate(self, *, remove=False, wayland=False):
        if not remove:
            self.verify()
        exe = self.current / ENTRIES[self.rid]
        owner = hashlib.sha256(os.fsencode(self.root)).hexdigest()
        if self.rid == "linux-x64":
            applications = xdg_data() / "applications"
            mime = xdg_data() / "mime"
            desktop = applications / (PRODUCT + ".desktop")
            types = mime / "packages" / (PRODUCT + ".xml")
            if not str(exe).isprintable():
                raise ValueError("桌面入口路径包含控制字符。")
            # Desktop Entry Exec quoting is parsed twice and never through a shell.
            quoted = "".join(("\\" + c if c in '\\$"' or ord(c) == 96 else c) for c in str(exe))
            quoted = quoted.replace("\\", "\\\\").replace("%", "%%")
            icon = str(self.current / "PCLLF.png").replace("\\", "\\\\")
            command = '"' + quoted + '"' + (" --wayland" if wayland else "") + " %u"
            desktop_text = (f"[Desktop Entry]\nType=Application\nName=PCL Living Fork Preview\nExec={command}\n"
                            f"Icon={icon}\nTerminal=false\nCategories=Game;\nX-PCLLF-Owner={owner}\n"
                            "MimeType=x-scheme-handler/pcllf-preview;application/x-modrinth-modpack+zip;\n")
            mime_text = ('<?xml version="1.0" encoding="UTF-8"?>\n'
                         f'<!-- PCLLF-Owner={owner} -->\n'
                         '<mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">\n'
                         '  <mime-type type="application/x-modrinth-modpack+zip">'
                         '<comment>Modrinth Modpack</comment><glob pattern="*.mrpack"/></mime-type>\n</mime-info>\n')
            files = [(desktop, desktop_text), (types, mime_text)]
            changes = []
            for path, content in files:
                if linked(path) or (path.exists() and f"PCLLF-Owner={owner}" not in path.read_text(encoding="utf-8")):
                    if remove:
                        continue
                    raise ValueError("桌面入口已属于其他安装。")
                if not remove or path.exists():
                    changes.append((path, content))
            if not changes:
                return
            for path, content in changes:
                if remove:
                    path.unlink()
                else:
                    path.parent.mkdir(parents=True, exist_ok=True)
                    atomic(path, content.encode())
            for tool, folder in (("update-desktop-database", applications), ("update-mime-database", mime)):
                binary = Path("/usr/bin") / tool
                if binary.is_file() and folder.is_dir():
                    subprocess.run([binary, folder], check=False)
        elif self.rid == "win-x64":
            windows_links(exe, owner, remove)
        # Launch Services reads the URL and document declarations from the .app.


def windows_links(exe, owner, remove):
    import winreg
    classes = r"Software\Classes"
    prog = PRODUCT + ".Modpack"
    opened = classes + r"\.mrpack\OpenWithProgids"
    root = winreg.HKEY_CURRENT_USER

    def owned(path):
        try:
            with winreg.OpenKey(root, path) as key:
                try:
                    return winreg.QueryValueEx(key, "PCLLFOwner")[0] == owner
                except FileNotFoundError:
                    return False
        except FileNotFoundError:
            return None

    for name in ("pcllf-preview", prog):
        path = classes + "\\" + name
        status = owned(path)
        if status is False:
            if remove:
                continue
            raise ValueError("协议或文件关联由其他安装管理。")
        if remove:
            if not status:
                continue
            if name == prog:
                with contextlib.suppress(FileNotFoundError):
                    with winreg.OpenKey(root, opened, 0, winreg.KEY_SET_VALUE) as key:
                        winreg.DeleteValue(key, prog)
            for suffix in (r"\shell\open\command", r"\shell\open", r"\shell", ""):
                with contextlib.suppress(FileNotFoundError):
                    winreg.DeleteKey(root, path + suffix)
            continue
        with winreg.CreateKey(root, path) as key:
            winreg.SetValueEx(key, "PCLLFOwner", 0, winreg.REG_SZ, owner)
            winreg.SetValueEx(key, "", 0, winreg.REG_SZ, "PCL Living Fork Preview")
            if name != prog:
                winreg.SetValueEx(key, "URL Protocol", 0, winreg.REG_SZ, "")
        with winreg.CreateKey(root, path + r"\shell\open\command") as key:
            winreg.SetValueEx(key, "", 0, winreg.REG_SZ, f'"{exe}" "%1"')
        if name == prog:
            with winreg.CreateKey(root, opened) as key:
                winreg.SetValueEx(key, prog, 0, winreg.REG_NONE, b"")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, help="Dedicated installation directory outside the game and profile")
    commands = parser.add_subparsers(dest="action", required=True)
    install = commands.add_parser("install", help="Verify and install or upgrade")
    install.add_argument("archive", type=Path)
    install.add_argument("--sha256", required=True, type=str.lower, help="SHA-256 from a trusted source")
    integrate = commands.add_parser("integrate", help="Add per-user desktop or Open With entries")
    integrate.add_argument("--wayland", action="store_true", help="Linux desktop entry uses the native Wayland backend")
    for command in ("verify", "rollback", "uninstall"):
        commands.add_parser(command)
    args = parser.parse_args()
    rid = target()
    root = (args.root or default_root(rid)).expanduser().absolute()
    if args.action != "install" and not (root / STATE).exists():
        raise ValueError("此目录没有已登记的预览安装。")
    with exclusive(root):
        app = Installation(root, rid)
        if args.action == "install":
            app.install(args.archive, args.sha256)
        elif args.action == "rollback":
            app.activate(app.state["previous"])
        elif args.action == "verify":
            app.verify()
        elif args.action == "integrate":
            app.integrate(wayland=args.wayland)
        elif args.action == "uninstall":
            app.uninstall()
            print("已卸载预览程序并保留用户配置、凭据和游戏。")
            return
        print("预览程序", app.current if rid == "osx-arm64" else app.current / ENTRIES[rid])
        print("SHA-256", app.state["active"])


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, TypeError, KeyError, EOFError, zipfile.BadZipFile, tarfile.TarError) as error:
        sys.exit(f"未完成操作。{error}")
