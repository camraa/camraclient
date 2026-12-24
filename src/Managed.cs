using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace CamraClient;

/// <summary>.NET programs: their methods and instructions, read from the metadata. The assembly is never loaded.</summary>
static class Managed
{
    static readonly Dictionary<int, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => (int)(ushort)o.Value);

    static PEReader Open(byte[] data) => new(ImmutableCollectionsMarshal.AsImmutableArray(data));

    public static Dictionary<string, string>? Describe(byte[] data)
    {
        using var pe = Open(data);
        if (!pe.HasMetadata) return null;
        var m = pe.GetMetadataReader();
        var res = new Dictionary<string, string> { ["runtime"] = Binary.Clean(m.MetadataVersion) };
        if (m.IsAssembly)
        {
            var a = m.GetAssemblyDefinition();
            res["assembly"] = Binary.Clean($"{m.GetString(a.Name)} {a.Version}");
            foreach (var h in a.GetCustomAttributes())
            {
                var c = m.GetCustomAttribute(h);
                if (c.Constructor.Kind != HandleKind.MemberReference || m.GetMemberReference((MemberReferenceHandle)c.Constructor).Parent is not { Kind: HandleKind.TypeReference } t
                    || m.GetString(m.GetTypeReference((TypeReferenceHandle)t).Name) != "TargetFrameworkAttribute") continue;
                var b = m.GetBlobReader(c.Value);
                b.ReadUInt16();
                res["framework"] = Binary.Clean(b.ReadSerializedString() ?? "");
            }
        }
        res["types"] = m.TypeDefinitions.Count.ToString();
        res["methods"] = m.MethodDefinitions.Count.ToString();
        res["references"] = string.Join(", ", m.AssemblyReferences.Take(100).Select(h => m.GetAssemblyReference(h)).Select(a => Binary.Clean($"{m.GetString(a.Name)} {a.Version}")));
        return res;
    }

    /// <returns>false = only native code inside (mixed program): Code.cs reads it.</returns>
    public static bool Functions(BinaryReport r, ProgramCode c)
    {
        try
        {
            using var pe = Open(r.Data);
            var m = pe.GetMetadataReader();
            foreach (var h in m.MethodDefinitions)
            {
                var d = m.GetMethodDefinition(h);
                if (d.RelativeVirtualAddress == 0 || (d.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL) continue;
                var f = new CodeFunction { Rva = (uint)d.RelativeVirtualAddress, Token = MetadataTokens.GetToken(h), Named = true, Name = Name(m, h, true) };
                var hash = new Code.HashCode64();
                var shape = new List<ushort>();
                try
                {
                    f.Size = pe.GetMethodBody(d.RelativeVirtualAddress).GetILBytes()?.Length ?? 0;
                    foreach (var (_, code, text) in Il(pe, m, d))
                    {
                        f.Instructions++;
                        if (shape.Count < 4000) shape.Add((ushort)code.Value);
                        hash.Add(code.Name + " " + (code.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget ? "" : text));
                        if (code.OperandType == OperandType.InlineString) f.Uses.Add("s:" + text);
                        else if (code.OperandType == OperandType.InlineMethod) f.Uses.Add("i:" + text);
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or ArgumentException or InvalidOperationException) { continue; } // encrypted by a protector, or damaged
                f.Hash = hash.Value;
                f.Shape = shape.ToArray();
                if (f.Instructions > 0) c.Functions.Add(f);
            }
        }
        catch (BadImageFormatException) { c.Note = "Métadonnées .NET illisibles (programme protégé ou abîmé)."; }
        return c.Functions.Count > 0;
    }

    public static List<CodeLine> Lines(BinaryReport r, CodeFunction f)
    {
        using var pe = Open(r.Data);
        var m = pe.GetMetadataReader();
        var d = m.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(f.Token));
        return Il(pe, m, d).Select(x =>
        {
            var branch = x.Code.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget;
            var shown = x.Code.OperandType == OperandType.InlineString ? "\"" + x.Text + "\"" : x.Text;
            return new CodeLine((uint)x.At, $"IL_{x.At:x4}  {x.Code.Name} {shown}".TrimEnd(), x.Code.Name + (branch ? "" : " " + x.Text));
        }).ToList();
    }

    static List<(int At, OpCode Code, string Text)> Il(PEReader pe, MetadataReader m, MethodDefinition d)
    {
        var res = new List<(int, OpCode, string)>();
        var b = pe.GetMethodBody(d.RelativeVirtualAddress).GetILReader();
        while (b.RemainingBytes > 0)
        {
            var at = b.Offset;
            int v = b.ReadByte();
            if (v == 0xFE) v = 0xFE00 | b.ReadByte();
            if (!Codes.TryGetValue(v, out var code)) throw new BadImageFormatException();
            string text;
            switch (code.OperandType)
            {
                case OperandType.InlineNone: text = ""; break;
                case OperandType.ShortInlineBrTarget: { var t = b.ReadSByte(); text = $"IL_{b.Offset + t:x4}"; break; }
                case OperandType.InlineBrTarget: { var t = b.ReadInt32(); text = $"IL_{b.Offset + t:x4}"; break; }
                case OperandType.ShortInlineI: text = b.ReadSByte().ToString(); break;
                case OperandType.ShortInlineVar: text = b.ReadByte().ToString(); break;
                case OperandType.InlineVar: text = b.ReadUInt16().ToString(); break;
                case OperandType.InlineI: text = b.ReadInt32().ToString(); break;
                case OperandType.InlineI8: text = b.ReadInt64().ToString(); break;
                case OperandType.ShortInlineR: text = b.ReadSingle().ToString(System.Globalization.CultureInfo.InvariantCulture); break;
                case OperandType.InlineR: text = b.ReadDouble().ToString(System.Globalization.CultureInfo.InvariantCulture); break;
                case OperandType.InlineString: text = Binary.Clean(m.GetUserString((UserStringHandle)MetadataTokens.Handle(b.ReadInt32()))); if (text.Length > 300) text = text[..300] + "…"; break;
                case OperandType.InlineSwitch: { var n = b.ReadInt32(); if (n < 0 || n > b.RemainingBytes / 4) throw new BadImageFormatException(); b.Offset += n * 4; text = n + " cas"; break; }
                default: text = Name(m, MetadataTokens.EntityHandle(b.ReadInt32())); break;
            }
            res.Add((at, code, text));
        }
        return res;
    }

    /// <param name="signature">With the number of parameters, to tell overloads apart.</param>
    static string Name(MetadataReader m, EntityHandle h, bool signature = false)
    {
        switch (h.Kind)
        {
            case HandleKind.MethodDefinition:
            {
                var d = m.GetMethodDefinition((MethodDefinitionHandle)h);
                var name = Name(m, d.GetDeclaringType()) + "." + Binary.Clean(m.GetString(d.Name));
                return signature ? $"{name}({Parameters(m, d.Signature)})" : name;
            }
            case HandleKind.FieldDefinition: { var d = m.GetFieldDefinition((FieldDefinitionHandle)h); return Name(m, d.GetDeclaringType()) + "." + Binary.Clean(m.GetString(d.Name)); }
            case HandleKind.TypeDefinition:
            {
                var d = m.GetTypeDefinition((TypeDefinitionHandle)h);
                var own = Binary.Clean(m.GetString(d.Name));
                var sb = own;
                var outer = d.GetDeclaringType();
                for (var depth = 0; !outer.IsNil && depth < 20; depth++) { d = m.GetTypeDefinition(outer); sb = Binary.Clean(m.GetString(d.Name)) + "+" + sb; outer = d.GetDeclaringType(); }
                return m.GetString(d.Namespace) is { Length: > 0 } ns ? Binary.Clean(ns) + "." + sb : sb;
            }
            case HandleKind.TypeReference: { var d = m.GetTypeReference((TypeReferenceHandle)h); return (m.GetString(d.Namespace) is { Length: > 0 } ns ? Binary.Clean(ns) + "." : "") + Binary.Clean(m.GetString(d.Name)); }
            case HandleKind.MemberReference: { var d = m.GetMemberReference((MemberReferenceHandle)h); return (d.Parent.Kind == HandleKind.MemberReference ? "" : Name(m, d.Parent)) + "." + Binary.Clean(m.GetString(d.Name)); }
            case HandleKind.MethodSpecification: { var d = m.GetMethodSpecification((MethodSpecificationHandle)h); return d.Method.Kind == HandleKind.MethodSpecification ? "?" : Name(m, d.Method); }
            case HandleKind.TypeSpecification:
            {
                // List<int>…: the generic type is enough here
                var b = m.GetBlobReader(m.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
                if (b.RemainingBytes < 2 || b.ReadByte() != 0x15) return "type";
                b.ReadByte();
                var t = b.ReadTypeHandle();
                return t.IsNil || t.Kind == HandleKind.TypeSpecification ? "type" : Name(m, t);
            }
            default: return h.Kind.ToString();
        }
    }

    static string Parameters(MetadataReader m, BlobHandle signature)
    {
        var b = m.GetBlobReader(signature);
        var header = b.ReadSignatureHeader();
        if (header.IsGeneric) b.ReadCompressedInteger();
        return b.ReadCompressedInteger().ToString();
    }
}
