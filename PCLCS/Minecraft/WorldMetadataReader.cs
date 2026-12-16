// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.IO;

namespace PCLCS;

/// <summary>
/// 从 level.dat 的 Data 标签读取的本地存档元数据。
/// </summary>
public sealed class WorldMetadataInfo {
    public string? Name { get; set; }
    public DateTime LastPlayedUtc { get; set; }
    public string? VersionName { get; set; }
    public int? DataVersion { get; set; }
    public int? GameMode { get; set; }
    public int? Difficulty { get; set; }
    public bool? Hardcore { get; set; }
    public bool? AllowCommands { get; set; }
    public bool? WasModded { get; set; }
    public bool? Snapshot { get; set; }
    public long? Seed { get; set; }
    public int? SpawnX { get; set; }
    public int? SpawnY { get; set; }
    public int? SpawnZ { get; set; }
    public int? PlayerX { get; set; }
    public int? PlayerZ { get; set; }
    public string? PlayerDimension { get; set; }
    internal string? LocalPlayerId { get; set; }
    public string? SpawnDimension { get; set; }
    public string[]? EnabledDataPacks { get; set; }
    public long? DayTime { get; set; }
    public long? Time { get; set; }
}

/// <summary>
/// 读取已经解压的 NBT 流，不管理文件路径、压缩或输入流的生命周期。
/// </summary>
public static class WorldMetadataReader {
    /// <summary>
    /// 基础读取在取得名称与最后游玩时间后结束；详情读取继续读取整个 Data 标签。
    /// </summary>
    /// <param name="input">位于 NBT 根标签起始处的流；读取后保持打开。</param>
    /// <param name="details">是否读取详情字段，并允许返回没有最后游玩时间的旧存档。</param>
    /// <returns>没有 Data 复合标签，或基础读取没有有效最后游玩时间时返回 null。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> 为 null。</exception>
    public static WorldMetadataInfo? Read(Stream input, bool details) {
        if (input is null) throw new ArgumentNullException(nameof(input));
        return new Parser(input).Read(details);
    }

    internal static WorldMetadataInfo ReadCompanion(Stream input, bool player) =>
        new Parser(input).ReadCompanion(player);

    private sealed class Parser {
        private readonly Stream _input;
        private readonly WorldMetadataInfo _result = new();
        private int _budget = 16 * 1024 * 1024;

        internal Parser(Stream input) {
            _input = input;
        }

        internal WorldMetadataInfo ReadCompanion(bool player) {
            if (ByteValue()!=10) throw new InvalidDataException();
            StringValue();
            if (player) ReadExtra("Player");
            else {
                while (true) {
                    int kind = ByteValue();
                    if (kind == 0) break;
                    if (StringValue()=="data" && kind==10) ReadExtra("WorldGenSettings");
                    else Skip(kind,0);
                }
            }
            return _result;
        }

        internal WorldMetadataInfo? Read(bool details) {
            if (ByteValue() != 10) return null;
            StringValue();
            while (true) {
                int kind = ByteValue();
                if (kind == 0) break;
                string key = StringValue();
                if (kind == 10 && key == "Data") {
                    ReadData(details);
                    return !details && _result.LastPlayedUtc == DateTime.MinValue ? null : _result;
                }
                Skip(kind, 0);
            }
            return null;
        }

        private void ReadData(bool details) {
            while (true) {
                int kind = ByteValue();
                if (kind == 0) return;
                string key = StringValue();
                if (key == "LevelName" && kind == 8) {
                    _result.Name = StringValue();
                } else if (key == "LastPlayed" && kind == 4) {
                    long timestamp = LongValue();
                    if (timestamp > 0) _result.LastPlayedUtc = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).UtcDateTime;
                } else if (details && kind == 3 && (key == "GameType" || key == "Difficulty" || key == "DataVersion" || key == "SpawnX" || key == "SpawnY" || key == "SpawnZ")) {
                    int number = IntValue();
                    switch (key) {
                    case "GameType": _result.GameMode = number; break;
                    case "Difficulty": _result.Difficulty = number; break;
                    case "DataVersion": _result.DataVersion = number; break;
                    case "SpawnX": _result.SpawnX = number; break;
                    case "SpawnY": _result.SpawnY = number; break;
                    case "SpawnZ": _result.SpawnZ = number; break;
                    }
                } else if (details && kind == 1 && (key == "hardcore" || key == "allowCommands" || key == "WasModded" || key == "Difficulty")) {
                    int number = ByteValue();
                    switch (key) {
                    case "hardcore": _result.Hardcore = number != 0; break;
                    case "allowCommands": _result.AllowCommands = number != 0; break;
                    case "WasModded": _result.WasModded = number != 0; break;
                    case "Difficulty": _result.Difficulty = number; break;
                    }
                } else if (details && kind == 4 && (key == "RandomSeed" || key == "Time" || key == "DayTime")) {
                    long number = LongValue();
                    switch (key) {
                    case "RandomSeed": if (!_result.Seed.HasValue) _result.Seed = number; break;
                    case "Time": _result.Time = number; break;
                    case "DayTime": _result.DayTime = number; break;
                    }
                } else if (details && kind==11 && key=="singleplayer_uuid") {
                    int count=IntValue();
                    if(count==4) {
                        string value=$"{IntValue():x8}{IntValue():x8}{IntValue():x8}{IntValue():x8}";
                        _result.LocalPlayerId=Guid.ParseExact(value,"N").ToString("D");
                    } else Discard((long)count*4);
                } else if (details && kind == 10 && (key == "Version" || key == "WorldGenSettings" || key == "Player" || key == "spawn" || key == "DataPacks")) {
                    ReadExtra(key);
                } else {
                    Skip(kind, 0);
                }
                if (!details && _result.Name is not null && _result.LastPlayedUtc != DateTime.MinValue) return;
            }
        }

        private void ReadExtra(string section) {
            while (true) {
                int kind = ByteValue();
                if (kind == 0) return;
                string key = StringValue();
                if (section == "Version" && key == "Name" && kind == 8) {
                    _result.VersionName = StringValue();
                } else if (section == "Version" && key == "Snapshot" && kind == 1) {
                    _result.Snapshot = ByteValue() != 0;
                } else if (section == "WorldGenSettings" && key == "seed" && kind == 4) {
                    _result.Seed = LongValue();
                } else if (section == "Player" && key == "Dimension" && (kind == 8 || kind == 3)) {
                    _result.PlayerDimension = kind == 8 ? StringValue() : IntValue().ToString();
                } else if (section == "Player" && key == "Pos" && kind == 9) {
                    int element = ByteValue(), count = IntValue();
                    if (count < 0 || count > 100000) throw new InvalidDataException();
                    if (element == 6 && count == 3) {
                        double x = BitConverter.Int64BitsToDouble(LongValue());
                        LongValue();
                        double z = BitConverter.Int64BitsToDouble(LongValue());
                        if (Math.Abs(x) <= 30000000 && Math.Abs(z) <= 30000000) {
                            _result.PlayerX = (int)Math.Floor(x);
                            _result.PlayerZ = (int)Math.Floor(z);
                        }
                    } else for (int i=0; i<count; i++) Skip(element,2);
                } else if (section=="DataPacks" && key=="Enabled" && kind==9) {
                    int type=ByteValue(),count=IntValue();
                    if(count<0 || count>100000) throw new InvalidDataException();
                    if(type==8 && count<=4096) {
                        var dataPacks=new string[count];
                        for(int i=0;i<count;i++) dataPacks[i]=StringValue();
                        _result.EnabledDataPacks=dataPacks;
                    } else for(int i=0;i<count;i++) Skip(type,2);
                } else if (section == "spawn" && key == "dimension" && kind == 8) {
                    _result.SpawnDimension=StringValue();
                } else if (section == "spawn" && key == "pos" && kind == 11) {
                    int count = IntValue();
                    if (count == 3) {
                        _result.SpawnX = IntValue();
                        _result.SpawnY = IntValue();
                        _result.SpawnZ = IntValue();
                    } else Discard(checked(count*4));
                } else {
                    Skip(kind, 1);
                }
            }
        }

        private int ByteValue() {
            _budget -= 1;
            if (_budget < 0) throw new InvalidDataException("存档元数据超过读取限制。");
            int value = _input.ReadByte();
            if (value < 0) throw new EndOfStreamException();
            return value;
        }

        private int IntValue() {
            uint value = 0;
            for (int index = 0; index < 4; index++) {
                value = (value << 8) | (uint) ByteValue();
            }
            return unchecked((int) value);
        }

        private long LongValue() {
            ulong value = 0;
            for (int index = 0; index < 8; index++) {
                value = (value << 8) | (byte) ByteValue();
            }
            return unchecked((long) value);
        }

        private string StringValue() {
            int length = (ByteValue() << 8) | ByteValue();
            byte[] bytes = new byte[length];
            for (int index = 0; index < length; index++) {
                bytes[index] = (byte) ByteValue();
            }
            return DecodeModifiedUtf8(bytes);
        }

        private static string DecodeModifiedUtf8(byte[] bytes) {
            if (bytes.Length == 0) return "";
            char[] chars = new char[bytes.Length];
            int count = 0;
            int index = 0;
            while (index < bytes.Length) {
                byte b0 = bytes[index];
                if (b0 < 0x80) {
                    chars[count++] = (char) b0;
                    index++;
                    continue;
                }
                if (b0 == 0xC0) {
                    if (index + 1 < bytes.Length && bytes[index + 1] == 0x80) {
                        chars[count++] = '\0';
                        index += 2;
                    } else {
                        chars[count++] = '\uFFFD';
                        index++;
                    }
                    continue;
                }
                if (b0 >= 0xC2 && b0 <= 0xDF) {
                    if (index + 1 < bytes.Length && IsContinuation(bytes[index + 1])) {
                        chars[count++] = (char) (((b0 & 0x1F) << 6) | (bytes[index + 1] & 0x3F));
                        index += 2;
                    } else {
                        chars[count++] = '\uFFFD';
                        index++;
                    }
                    continue;
                }
                if (b0 >= 0xE0 && b0 <= 0xEF) {
                    if (index + 1 >= bytes.Length) {
                        chars[count++] = '\uFFFD';
                        index++;
                        continue;
                    }
                    byte b1 = bytes[index + 1];
                    bool validSecond = b0 == 0xE0 ? b1 >= 0xA0 && b1 <= 0xBF : IsContinuation(b1);
                    if (!validSecond) {
                        chars[count++] = '\uFFFD';
                        index++;
                        continue;
                    }
                    if (index + 2 >= bytes.Length || !IsContinuation(bytes[index + 2])) {
                        chars[count++] = '\uFFFD';
                        index += 2;
                        continue;
                    }
                    int codeUnit = ((b0 & 0x0F) << 12) | ((b1 & 0x3F) << 6) | (bytes[index + 2] & 0x3F);
                    if (codeUnit >= 0xD800 && codeUnit <= 0xDBFF) {
                        if (index + 5 < bytes.Length &&
                            bytes[index + 3] == 0xED &&
                            bytes[index + 4] >= 0xB0 && bytes[index + 4] <= 0xBF &&
                            IsContinuation(bytes[index + 5])) {
                            int low = ((bytes[index + 3] & 0x0F) << 12) | ((bytes[index + 4] & 0x3F) << 6) | (bytes[index + 5] & 0x3F);
                            chars[count++] = (char) codeUnit;
                            chars[count++] = (char) low;
                            index += 6;
                        } else {
                            chars[count++] = '\uFFFD';
                            index += 3;
                        }
                        continue;
                    }
                    if (codeUnit >= 0xDC00 && codeUnit <= 0xDFFF) {
                        chars[count++] = '\uFFFD';
                        index += 3;
                        continue;
                    }
                    chars[count++] = (char) codeUnit;
                    index += 3;
                    continue;
                }
                if (b0 >= 0xF0 && b0 <= 0xF4) {
                    if (index + 1 >= bytes.Length) {
                        chars[count++] = '\uFFFD';
                        index++;
                        continue;
                    }
                    byte b1 = bytes[index + 1];
                    bool validSecond = b0 == 0xF0 ? b1 >= 0x90 && b1 <= 0xBF
                        : b0 == 0xF4 ? b1 >= 0x80 && b1 <= 0x8F
                        : IsContinuation(b1);
                    if (!validSecond) {
                        chars[count++] = '\uFFFD';
                        index++;
                        continue;
                    }
                    if (index + 2 >= bytes.Length || !IsContinuation(bytes[index + 2])) {
                        chars[count++] = '\uFFFD';
                        index += 2;
                        continue;
                    }
                    if (index + 3 >= bytes.Length || !IsContinuation(bytes[index + 3])) {
                        chars[count++] = '\uFFFD';
                        index += 3;
                        continue;
                    }
                    int codePoint = ((b0 & 0x07) << 18) | ((b1 & 0x3F) << 12) | ((bytes[index + 2] & 0x3F) << 6) | (bytes[index + 3] & 0x3F);
                    int offset = codePoint - 0x10000;
                    chars[count++] = (char) (0xD800 | (offset >> 10));
                    chars[count++] = (char) (0xDC00 | (offset & 0x3FF));
                    index += 4;
                    continue;
                }
                chars[count++] = '\uFFFD';
                index++;
            }
            return new string(chars, 0, count);
        }

        private static bool IsContinuation(byte value) => (value & 0xC0) == 0x80;

        private void Discard(long count) {
            if (count < 0 || count > _budget) throw new InvalidDataException("存档元数据长度无效。");
            for (long index = 1; index <= count; index++) {
                ByteValue();
            }
        }

        private void Skip(int kind, int depth) {
            if (depth > 64) throw new InvalidDataException("存档元数据层级过深。");
            switch (kind) {
            case 0: return;
            case 1: Discard(1); break;
            case 2: Discard(2); break;
            case 3:
            case 5: Discard(4); break;
            case 4:
            case 6: Discard(8); break;
            case 7: Discard(IntValue()); break;
            case 8: StringValue(); break;
            case 9:
                int element = ByteValue();
                int count = IntValue();
                if (count < 0 || count > 100000) throw new InvalidDataException("存档元数据列表长度无效。");
                for (int index = 1; index <= count; index++) {
                    Skip(element, depth + 1);
                }
                break;
            case 10:
                while (true) {
                    int child = ByteValue();
                    if (child == 0) break;
                    StringValue();
                    Skip(child, depth + 1);
                }
                break;
            case 11: Discard((long) IntValue() * 4); break;
            case 12: Discard((long) IntValue() * 8); break;
            default: throw new InvalidDataException("未知的存档元数据类型。");
            }
        }
    }
}
