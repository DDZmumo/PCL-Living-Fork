// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System.Linq;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        // Reads only class metadata; never loads, invokes or rewrites mod code. Limits also apply to malformed class attributes.
        private sealed class LegacyClassReader : global::System.IDisposable
        {
            private readonly global::System.IO.BinaryReader Reader;
            private global::System.Int64 Remaining;
            private global::System.Object[] Pool;
            private static readonly global::System.Text.UTF8Encoding StrictUtf8 = new global::System.Text.UTF8Encoding(false, true);
            private class PoolReference
            {
                public global::System.Int32 Kind;
                public global::System.Int32 First;
                public global::System.Int32 Second;
                public PoolReference(global::System.Int32 Kind, global::System.Int32 First, global::System.Int32 Second = 0)
                {
                    this.Kind = Kind;
                    this.First = First;
                    this.Second = Second;
                }
            }
            public LegacyClassReader(global::System.IO.Stream Stream, global::System.Int64 Length)
            {
                this.Reader = new global::System.IO.BinaryReader(new global::System.IO.BufferedStream(Stream, 8192), global::System.Text.Encoding.UTF8, false);
                this.Remaining = Length;
            }
            public void Dispose()
            {
                this.Reader.Dispose();
            }
            private global::System.Byte[] Bytes(global::System.Int32 Count)
            {
                if ((((Count) < (0)) || ((global::System.Int64)(Count) > (this.Remaining))))
                    throw new global::System.IO.InvalidDataException("无效的类声明长度");
                global::System.Byte[] Value = this.Reader.ReadBytes(Count);
                if (((Value.Length) != (Count)))
                    throw new global::System.IO.EndOfStreamException();
                this.Remaining -= (global::System.Int64)Count;
                return Value;
            }
            private global::System.Int32 U1()
            {
                if (((this.Remaining) < 1L))
                    throw new global::System.IO.EndOfStreamException();
                this.Remaining -= 1L;
                return (global::System.Int32)this.Reader.ReadByte();
            }
            private global::System.Int32 U2()
            {
                return (((this.U1()) * (256)) + (this.U1()));
            }
            private global::System.Int64 U4()
            {
                return (((((global::System.Int64)this.U2())) * 65536L) + (global::System.Int64)(this.U2()));
            }
            private void Skip(global::System.Int64 Count)
            {
                if ((((Count) < 0L) || ((Count) > (this.Remaining))))
                    throw new global::System.IO.InvalidDataException("无效的类声明长度");
                while (((Count) > 0L))
                {
                    global::System.Int32 Part = (global::System.Int32)global::System.Math.Min(8192L, Count);
                    this.Bytes(Part);
                    Count -= (global::System.Int64)Part;
                }
            }
            private global::System.Object Constant(global::System.Int32 Index)
            {
                if ((((Index) <= (0)) || ((Index) >= (this.Pool.Length))))
                    throw new global::System.IO.InvalidDataException("无效的常量索引");
                return this.Pool[Index];
            }
            private global::System.String Utf(global::System.Int32 Index)
            {
                global::System.String Value = this.Constant(Index) as string;
                if (Value is null)
                    throw new global::System.IO.InvalidDataException("无效的文本常量");
                return Value;
            }
            private static global::System.String ModifiedUtf8(global::System.Byte[] Value)
            {
                try
                {
                    return LegacyClassReader.StrictUtf8.GetString(Value);
                }
                catch (global::System.Text.DecoderFallbackException )
                {
                    // Java encodes NUL and UTF-16 surrogates differently from standard UTF-8.
                }
                var Result = new global::System.Text.StringBuilder();
                var Index = default(global::System.Int32);
                while (((Index) < (Value.Length)))
                {
                    global::System.Int32 First = (global::System.Int32)Value[Index];
                    global::System.Int32 Code;
                    global::System.Int32 Count;
                    if (((First) < (128)))
                    {
                        Code = First;
                        Count = 1;
                    }
                    else if ((((((First) & (0xE0)))) == (0xC0)))
                    {
                        Code = ((First) & (0x1F));
                        Count = 2;
                    }
                    else if ((((((First) & (0xF0)))) == (0xE0)))
                    {
                        Code = ((First) & (0xF));
                        Count = 3;
                    }
                    else
                    {
                        throw new global::System.IO.InvalidDataException("无效的 Java UTF-8 常量");
                    }
                    if ((((Index) + (Count)) > (Value.Length)))
                        throw new global::System.IO.InvalidDataException("截断的 Java UTF-8 常量");
                    for (global::System.Int32 Offset = 1, loopTo = (Count) - (1); Offset <= loopTo; Offset++)
                    {
                        global::System.Byte NextByte = Value[(Index) + (Offset)];
                        if ((((((global::System.Int32)(NextByte) & (0xC0)))) != (0x80)))
                            throw new global::System.IO.InvalidDataException("无效的 Java UTF-8 常量");
                        Code = (((Code) * (64)) + ((((global::System.Int32)(NextByte) & (0x3F)))));
                    }
                    Result.Append(global::Microsoft.VisualBasic.Strings.ChrW(Code));
                    Index += Count;
                }
                return Result.ToString();
            }
            private global::System.String ReferencedName(global::System.Int32 Index)
            {
                LegacyClassReader.PoolReference Value = this.Constant(Index) as LegacyClassReader.PoolReference;
                if ((Value is null || ((Value.Kind) != (7))))
                    return "";
                return this.Utf(Value.First);
            }
            public global::Newtonsoft.Json.Linq.JObject ReadMod(global::System.Int32 CoreMode = 0)
            {
                if (((this.U4()) != (0xCAFEBABEL)))
                    throw new global::System.IO.InvalidDataException("无效的 Java 类文件");
                this.Skip(4L);
                this.Pool = new global::System.Object[(this.U2())];
                global::System.Int32 Index = 1;
                while (((Index) < (this.Pool.Length)))
                {
                    global::System.Int32 Kind = this.U1();
                    switch (Kind)
                    {
                        case 1:
                            {
                                this.Pool[Index] = LegacyClassReader.ModifiedUtf8(this.Bytes(this.U2()));
                                break;
                            }
                        case 3:
                            {
                                this.Pool[Index] = this.U4();
                                break;
                            }
                        case 4:
                            {
                                this.Skip(4L);
                                break;
                            }
                        case 5:
                        case 6:
                            {
                                this.Skip(8L);
                                Index += 1;
                                break;
                            }
                        case 7:
                        case 8:
                        case 16:
                        case 19:
                        case 20:
                            {
                                this.Pool[Index] = new LegacyClassReader.PoolReference(Kind, this.U2());
                                break;
                            }
                        case 9:
                        case 10:
                        case 11:
                        case 12:
                        case 17:
                        case 18:
                            {
                                this.Pool[Index] = new LegacyClassReader.PoolReference(Kind, this.U2(), this.U2());
                                break;
                            }
                        case 15:
                            {
                                this.Skip(3L);
                                break;
                            }

                        default:
                            {
                                throw new global::System.IO.InvalidDataException("未知的 Java 常量类型");
                            }
                    }
                    Index += 1;
                }
                if ((((CoreMode) == (0)) && (!(Pool.Any(Value => ((global::System.Object.Equals(Value, "Lnet/minecraftforge/fml/common/Mod;")) || (global::System.Object.Equals(Value, "Lcpw/mods/fml/common/Mod;"))))))))
                    return (global::Newtonsoft.Json.Linq.JObject)null;
                this.Skip(4L);
                global::System.String Superclass = this.ReferencedName(this.U2());
                var Core = new global::Newtonsoft.Json.Linq.JObject();
                if ((((CoreMode) == (2)) && (!(new[] { "net/minecraftforge/fml/common/DummyModContainer", "cpw/mods/fml/common/DummyModContainer" }.Contains(Superclass)))))
                    return (global::Newtonsoft.Json.Linq.JObject)null;
                this.Skip((((global::System.Int64)this.U2())) * 2L);
                for (global::System.Int32 MemberKind = 1; MemberKind <= 2; MemberKind++)
                {
                    global::System.Int32 Members = this.U2();
                    for (global::System.Int32 Member = 1, loopTo = Members; Member <= loopTo; Member++)
                    {
                        this.Skip(2L);
                        global::System.String MemberName = this.Utf(this.U2());
                        global::System.String Descriptor = this.Utf(this.U2());
                        global::System.Int32 Attributes = this.U2();
                        for (global::System.Int32 Attribute = 1, loopTo1 = Attributes; Attribute <= loopTo1; Attribute++)
                        {
                            global::System.String Name = this.Utf(this.U2());
                            global::System.Int64 Length = this.U4();
                            global::System.Int64 Before = this.Remaining;
                            if (((((MemberKind) == (2)) && (Name == "Code")) && (((((((((CoreMode) == (1)) && (MemberName == "getModContainerClass")) && (Descriptor == "()Ljava/lang/String;")))) || ((((((CoreMode) == (2)) && (MemberName == "<init>")) && (Descriptor == "()V")))))))))
                            {
                                this.Skip(4L);
                                global::System.Int64 CodeLength = this.U4();
                                if (((CodeLength) > 65535L))
                                    throw new global::System.IO.InvalidDataException("类方法超过读取上限");
                                Core = this.ReadCoreCode(this.Bytes((global::System.Int32)CodeLength), CoreMode);
                            }
                            this.Skip((Length) - ((((Before) - (this.Remaining)))));
                        }
                    }
                }
                if (((CoreMode) != (0)))
                    return Core;
                global::System.Int32 ClassAttributes = this.U2();
                global::Newtonsoft.Json.Linq.JObject Result = (global::Newtonsoft.Json.Linq.JObject)null;
                for (global::System.Int32 Attribute = 1, loopTo2 = ClassAttributes; Attribute <= loopTo2; Attribute++)
                {
                    global::System.String Name = this.Utf(this.U2());
                    global::System.Int64 Length = this.U4();
                    global::System.Int64 Before = this.Remaining;
                    if ((Name == "RuntimeVisibleAnnotations"))
                    {
                        global::System.Int32 Count = this.U2();
                        for (global::System.Int32 Annotation = 1, loopTo3 = Count; Annotation <= loopTo3; Annotation++)
                        {
                            global::System.String Kind = (global::System.String)null;
                            var Value = this.ReadAnnotation(0, ref Kind);
                            if (((Kind == "Lnet/minecraftforge/fml/common/Mod;") || (Kind == "Lcpw/mods/fml/common/Mod;")))
                                Result = Value;
                        }
                    }
                    this.Skip((Length) - ((((Before) - (this.Remaining)))));
                }
                return Result;
            }
            private global::Newtonsoft.Json.Linq.JObject ReadCoreCode(global::System.Byte[] Code, global::System.Int32 Mode)
            {
                var Result = new global::Newtonsoft.Json.Linq.JObject();
                var Index = default(global::System.Int32);
                global::System.String PreviousString = (global::System.String)null;
                global::System.String PreviousClass = (global::System.String)null;
                global::System.Boolean Conditional = false;
                while (((Index) < (Code.Length)))
                {
                    global::System.Int32 Op = (global::System.Int32)Code[Index];
                    global::System.Int32 Operands;
                    switch (Op)
                    {
                        case var @case when 0 <= @case && @case <= 15:
                        case var case1 when 26 <= case1 && case1 <= 53:
                        case var case2 when 59 <= case2 && case2 <= 131:
                        case var case3 when 133 <= case3 && case3 <= 152:
                        case var case4 when 172 <= case4 && case4 <= 177:
                        case 190:
                        case 191:
                        case 194:
                        case 195:
                            {
                                Operands = 0;
                                break;
                            }
                        case 16:
                        case 18:
                        case var case5 when 21 <= case5 && case5 <= 25:
                        case var case6 when 54 <= case6 && case6 <= 58:
                        case 188:
                            {
                                Operands = 1;
                                break;
                            }
                        case 17:
                        case 19:
                        case 20:
                        case 132:
                        case var case7 when 178 <= case7 && case7 <= 184:
                        case 187:
                        case 189:
                        case 192:
                        case 193:
                            {
                                Operands = 2;
                                break;
                            }
                        case 185:
                        case 186:
                            {
                                Operands = 4;
                                break;
                            }
                        case 197:
                            {
                                Operands = 3;
                                break;
                            }
                        case var case8 when 153 <= case8 && case8 <= 168:
                        case 198:
                        case 199:
                            {
                                if (((Mode) != (1)))
                                    return new global::Newtonsoft.Json.Linq.JObject();
                                Conditional = true;
                                Operands = 2;
                                break;
                            }
                        case 200:
                        case 201:
                            {
                                if (((Mode) != (1)))
                                    return new global::Newtonsoft.Json.Linq.JObject();
                                Conditional = true;
                                Operands = 4;
                                break;
                            }

                        default:
                            {
                                return new global::Newtonsoft.Json.Linq.JObject(); // Branches, switches and dynamic/wide code are deliberately not inferred.
                            }
                    }
                    if ((((Index) + (Operands)) >= (Code.Length)))
                        throw new global::System.IO.InvalidDataException("截断的类方法");
                    global::System.Int32 Argument = ((Operands) == (0)) ? (0) : ((((Operands) == (1)) ? (((global::System.Int32)Code[(Index) + (1)])) : (((((global::System.Int32)Code[(Index) + (1)])) * (256)) + (global::System.Int32)(Code[(Index) + (2)]))));
                    global::System.String Literal = (global::System.String)null;
                    global::System.String ClassLiteral = (global::System.String)null;
                    if ((((Op) == (18)) || ((Op) == (19))))
                    {
                        LegacyClassReader.PoolReference Reference = this.Constant(Argument) as LegacyClassReader.PoolReference;
                        if ((Reference is not null && ((Reference.Kind) == (8))))
                            Literal = this.Utf(Reference.First);
                        if ((Reference is not null && ((Reference.Kind) == (7))))
                            ClassLiteral = this.Utf(Reference.First).Replace('/', '.');
                    }
                    if (((((Mode) == (1)) && ((Op) == (182))) && PreviousClass is not null))
                    {
                        LegacyClassReader.PoolReference Method = this.Constant(Argument) as LegacyClassReader.PoolReference;
                        if (((Method is not null && ((Method.Kind) == (10))) && (this.ReferencedName(Method.First) == "java/lang/Class")))
                        {
                            LegacyClassReader.PoolReference NameType = this.Constant(Method.Second) as LegacyClassReader.PoolReference;
                            if ((((NameType is not null && ((NameType.Kind) == (12))) && (this.Utf(NameType.First) == "getName")) && (this.Utf(NameType.Second) == "()Ljava/lang/String;")))
                                Literal = PreviousClass;
                        }
                    }
                    if (((((Mode) == (1)) && ((Op) == (176))) && PreviousString is not null))
                    {
                        Result["container"] = PreviousString;
                        Result["uncertain"] = Conditional;
                        return Result;
                    }
                    if ((((Mode) == (2)) && ((Op) == (181))))
                    {
                        LegacyClassReader.PoolReference Field = this.Constant(Argument) as LegacyClassReader.PoolReference;
                        if (((Field is not null && ((Field.Kind) == (9))) && (new[] { "net/minecraftforge/fml/common/ModMetadata", "cpw/mods/fml/common/ModMetadata" }.Contains(this.ReferencedName(Field.First)))))
                        {
                            LegacyClassReader.PoolReference NameType = this.Constant(Field.Second) as LegacyClassReader.PoolReference;
                            if (((NameType is not null && ((NameType.Kind) == (12))) && (this.Utf(NameType.Second) == "Ljava/lang/String;")))
                            {
                                global::System.String Name = this.Utf(NameType.First);
                                if (new[] { "modId", "name", "version" }.Contains(Name))
                                    Result[Name] = PreviousString is null ? (global::Newtonsoft.Json.Linq.JValue.CreateNull()) : (new global::Newtonsoft.Json.Linq.JValue(PreviousString));
                            }
                        }
                    }
                    PreviousString = Literal;
                    PreviousClass = ClassLiteral;
                    Index += ((1) + (Operands));
                }
                return ((Mode) == (2)) ? (Result) : (new global::Newtonsoft.Json.Linq.JObject());
            }
            private global::Newtonsoft.Json.Linq.JObject ReadAnnotation(global::System.Int32 Depth, ref global::System.String Kind)
            {
                if (((Depth) > (16)))
                    throw new global::System.IO.InvalidDataException("Java 注解嵌套过深");
                Kind = this.Utf(this.U2());
                var Result = new global::Newtonsoft.Json.Linq.JObject();
                global::System.Int32 Count = this.U2();
                for (global::System.Int32 Pair = 1, loopTo = Count; Pair <= loopTo; Pair++)
                {
                    global::System.String Name = this.Utf(this.U2());
                    Result[Name] = this.ReadElement((Depth) + (1));
                }
                return Result;
            }
            private global::Newtonsoft.Json.Linq.JToken ReadElement(global::System.Int32 Depth)
            {
                if (((Depth) > (16)))
                    throw new global::System.IO.InvalidDataException("Java 注解嵌套过深");
                switch (global::Microsoft.VisualBasic.Strings.ChrW(this.U1()))
                {
                    case 's':
                        {
                            return new global::Newtonsoft.Json.Linq.JValue(this.Utf(this.U2()));
                        }
                    case 'Z':
                        {
                            return new global::Newtonsoft.Json.Linq.JValue((global::System.Convert.ToInt64(this.Constant(this.U2()), global::System.Globalization.CultureInfo.InvariantCulture)) != 0L);
                        }
                    case 'B':
                    case 'C':
                    case 'D':
                    case 'F':
                    case 'I':
                    case 'J':
                    case 'S':
                        {
                            this.Skip(2L);
                            return global::Newtonsoft.Json.Linq.JValue.CreateNull();
                        }
                    case 'e':
                        {
                            this.Skip(4L);
                            return global::Newtonsoft.Json.Linq.JValue.CreateNull();
                        }
                    case 'c':
                        {
                            this.Skip(2L);
                            return global::Newtonsoft.Json.Linq.JValue.CreateNull();
                        }
                    case '@':
                        {
                            global::System.String Kind = (global::System.String)null;
                            return this.ReadAnnotation(Depth, ref Kind);
                        }
                    case '[':
                        {
                            var Result = new global::Newtonsoft.Json.Linq.JArray();
                            global::System.Int32 Count = this.U2();
                            for (global::System.Int32 Index = 1, loopTo = Count; Index <= loopTo; Index++)
                                Result.Add(this.ReadElement((Depth) + (1)));
                            return Result;
                        }

                    default:
                        {
                            throw new global::System.IO.InvalidDataException("未知的 Java 注解值");
                        }
                }
            }
        }
}
