#!/usr/bin/env python3
"""Exercise hosted job selection, branch rules and release boundaries offline."""
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys

import yaml

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github/workflows"
selector = runpy.run_path(str(ROOT / "scripts/Select-OnlineChecks.py"))
decide = selector["decide"]


def workflow(name):
    return yaml.load((WORKFLOWS / name).read_text(encoding="utf-8"), Loader=yaml.BaseLoader)


def main():
    if not __debug__:
        raise SystemExit("CI assertions require Python without -O")
    build = workflow("build.yml")
    events = build["on"]
    assert set(events) == {"pull_request", "push", "merge_group", "workflow_dispatch"}
    assert events["pull_request"]["branches"] == ["main", "migration/csharp-modern-dotnet", "NeurosamaTheme"]
    assert events["merge_group"] == {"types": ["checks_requested"], "branches": ["main", "NeurosamaTheme"]}
    assert events["push"]["branches"] == ["main", "NeurosamaTheme"]
    assert not any("paths" in trigger or "paths-ignore" in trigger for trigger in events.values())
    jobs = build["jobs"]
    names = {"scope": "Migration validation gate", "wpf": "Modern WPF gate",
             "neuro": "Neuro-sama assets and credits",
             "cnb": "Validate synthetic stable and preview mirroring",
             "gate": "LF CSharp NET10 WPF product and original consumer acceptance / Native product gate"}
    for key, expected in names.items():
        assert jobs[key]["name"] == expected, "main ruleset requires " + expected
    assert set(jobs) == {*names, "release"}
    assert "if" not in jobs["scope"] and jobs["gate"]["if"] == "always()"
    assert "&& '0' || '2'" in jobs["scope"]["steps"][0]["with"]["fetch-depth"], "Push needs all version tags"
    assert set(jobs["gate"]["needs"]) == set(jobs) - {"gate"}
    assert sum(job.get("runs-on") == "windows-latest" for job in jobs.values()) == 1
    assert not any("strategy" in job or "continue-on-error" in job for job in jobs.values())
    assert jobs["wpf"]["runs-on"] == "windows-latest"
    commands = [step["run"] for step in jobs["wpf"]["steps"] if "run" in step]
    assert "dotnet build modern/Main/PCL-Living-Fork.Modern.csproj -c Release" in commands[0]
    assert "EnableNeuroScene=$env:NEURO_SCENE" in commands[0]
    builds = [step for step in jobs["wpf"]["steps"] if "run" in step]
    assert builds[0]["env"]["NEURO_SCENE"] == "${{ needs.scope.outputs.neuro }}"
    assert all(s["if"] == "needs.scope.outputs.neuro == 'true'" for s in builds[1:])
    assert not any(s.get("continue-on-error") for s in builds)
    assert "BuildProjectReferences=false" in commands[1] and "EnableNeuroScene=true" in commands[1]
    assert "Build-NeuroRelease.ps1 -OfficialRelease" in commands[2]
    assert "PCLLF_NEURO_BUNDLE" in commands[3]
    for group in ("neuro-update-feed", "onboarding-backend", "music-controls", "neuro-catalog", "neuro-packed-assets"):
        assert group in commands[3], group
    assert "Check-NeuroAssets.py" in str(jobs["neuro"]) and "Check-Licenses.py" in str(jobs["neuro"])
    assert not any("secrets" in job for key, job in jobs.items() if key != "release")
    release = jobs["release"]
    assert release["uses"] == "./.github/workflows/native-main.yml"
    assert "refs/heads/main" in release["if"] and "github.event_name == 'push'" in release["if"]
    guard = jobs["gate"]["steps"][-1]
    assert guard["env"]["SELECTION_RESULT"] == "${{ needs.scope.result }}"
    assert "scripts/Check-CiGate.py" in guard["run"] and "for job in WPF CNB RELEASE NEURO" in guard["run"]
    for job in ("wpf", "cnb", "release", "neuro"):
        assert jobs[job]["needs"] == "scope"
        assert jobs["scope"]["outputs"][job] == "${{ steps.plan.outputs." + job + " }}"
        assert "needs.scope.outputs." + job + " == 'true'" in jobs[job]["if"]
        assert guard["env"][job.upper()+"_SELECTED"] == "${{ needs.scope.outputs."+job+" }}"
        assert guard["env"][job.upper()+"_RESULT"] == "${{ needs."+job+".result }}"
    checks = len(names)
    main_ref = "refs/heads/main"
    theme_ref = "refs/heads/NeurosamaTheme"
    for event in ("pull_request", "merge_group"):
        for branch in ("main", "NeurosamaTheme"):
            base = "refs/heads/" + branch
            sha = "1" * 40
            payload = {"pull_request": {"base": {"ref": branch, "sha": sha}, "head": {"ref": "topic"}},
                       "merge_group": {"base_ref": base, "base_sha": sha, "head_ref": "refs/heads/gh-readonly-queue/test"}}
            assert selector["review_base"](event, payload) == (base, sha)
            checks += 1
        for paths, expected in (
            (["README.md", "docs/assets/card.svg"], {"docs"}),
            (["scripts/Sync-CnbRelease.py"], {"cnb"}),
            (["docs/example.md", "modern/Main/FormMain.xaml.cs"], {"wpf"}),
            (["global.json", "scripts/Test-CnbTrigger.py"], {"wpf", "cnb"}),
            (["arbitrary/unknown"], {"wpf"}),
            (["docs/tool.py"], {"wpf"}),
            ([".github/workflows/build.yml"], {"wpf"}),
            ([], {"wpf", "cnb"}),
        ):
            result = decide(event, main_ref, paths, False)
            assert {key for key, value in result.items() if value} == expected, (event, paths, result)
            result = decide(event, theme_ref, paths, False)
            theme_expected = expected | ({"neuro"} if "wpf" in expected else set())
            assert {key for key, value in result.items() if value} == theme_expected, (event, paths, result)
            checks += 2
    for event in ("push", "workflow_dispatch"):
        for tagged in (False, True):
            result = decide(event, theme_ref, [], tagged)
            assert {key for key, value in result.items() if value} == {"wpf", "neuro", "cnb"}
            checks += 1
    assert not any(decide("push", main_ref, [], True).values())
    assert decide("push", main_ref, [], False)["release"]
    assert decide("workflow_dispatch", main_ref, [], True)["release"]
    assert not decide("workflow_dispatch", "refs/heads/topic", [], False)["release"]
    checks += 4
    reusable = workflow("native-main.yml")
    assert set(reusable["on"]) == {"workflow_call"}
    assert set(reusable["jobs"]) == {"native", "native-upgrade"}
    native = reusable["jobs"]["native"]
    assert native["env"]["NATIVE_CONFIGURATION"] == "Release" and "strategy" not in native
    steps = {step["id"]: step for step in native["steps"] if "id" in step}
    assert "if" not in steps["main"]
    assert "workflow_dispatch" in steps["interaction"]["if"]
    assert "Run actual Main facade feature groups" not in str(native)
    assert "--groups registry-data" in str(native)
    assert "--windows-links-only" in str(native) and "Test-MigrationResourcePaths.ps1" in str(native)
    assert "actions/setup-java" not in str(native)
    local = runpy.run_path(str(ROOT / "scripts/Test-LocalCi.py"))
    assert {"launcher-lifecycle", "launch-process", "account-ui", "glass-window", "updater", "pack-root-install",
            "shell-personalization", "music-controls", "glass-launch-log", "favorite-sharing", "onboarding-backend", "resource-detail-loader-filters"}.issubset(local["REVIEW"])
    assert set(local["EXPLICIT"]) == {"glass-onboarding-tour", "launch-relaunch", "mmc-launch-replay", "mmc-phase2-launch"}
    assert "registry-data" not in local["REVIEW"]
    checks += 5
    assert reusable["jobs"]["native-upgrade"]["needs"] == "native"
    package = steps["public_slim"]["run"]
    for term in ("-OfficialRelease", "if ($publishPackage)", "'public-prerelease'", "'public-release'",
                 "'refs/heads/main'", "release-receipt.json", "nativePayloadSha256"):
        assert term in package, term
    upload = next(s for s in native["steps"] if s.get("with", {}).get("name") == "${{ steps.public_slim.outputs.package_name }}-${{ github.run_attempt }}")
    assert upload["if"] == "steps.public_slim.outputs.ready == 'true'"
    assert upload["with"]["path"] == "artifacts/native-main/Release/${{ steps.public_slim.outputs.package_name }}/"
    checks += 1
    ps5_scripts = {
        path
        for job in reusable["jobs"].values()
        for step in job.get("steps", [])
        for path in re.findall(r"\bpowershell(?:\.exe)?\s[^\n]*?-File\s+([^\s\"'$]+\.ps1)", step.get("run", ""))
    }
    assert "scripts/Test-NativeLauncherSmoke.ps1" in ps5_scripts, "Actual PS5 cold entry was not covered"
    for path in sorted(ps5_scripts):
        raw = (ROOT / path).read_bytes()
        assert raw.isascii() or raw.startswith(b"\xef\xbb\xbf"), (path, "Windows PowerShell 5.1 needs a UTF-8 BOM for non-ASCII source")
        checks += 1
    for selection, selected, validation, passed in (
        ("success", "true", "success", True),
        ("success", "true", "failure", False),
        ("success", "true", "cancelled", False),
        ("success", "true", "skipped", False),
        ("success", "false", "skipped", True),
        ("success", "false", "failure", False),
        ("success", "false", "success", False),
        ("failure", "", "skipped", False),
        ("cancelled", "true", "success", False),
        ("skipped", "false", "skipped", False),
        ("success", "", "skipped", False),
        ("success", "unexpected", "success", False),
    ):
        environment = {key: value for key, value in os.environ.items() if key not in {"SELECTION_RESULT", "VALIDATION_SELECTED", "VALIDATION_RESULT"}}
        environment.update(SELECTION_RESULT=selection, VALIDATION_SELECTED=selected, VALIDATION_RESULT=validation)
        result = subprocess.run([sys.executable, str(ROOT / "scripts/Check-CiGate.py")], env=environment, capture_output=True, text=True, timeout=10)
        assert (result.returncode == 0) is passed, (selection, selected, validation, result.stdout, result.stderr)
        checks += 1
    print(f"PASS {checks} hosted CI routing, required status and release gate checks.")


if __name__ == "__main__":
    main()
