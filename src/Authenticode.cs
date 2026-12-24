using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;

namespace CamraClient;

/// <summary>The signature inside a Windows program: who signed, and whether the file changed since. Nothing is asked to the network.</summary>
static class Authenticode
{
    /// <param name="checksum">Position of the CheckSum field, and of the Security directory entry: both are left out of the signed hash, like the signature itself.</param>
    public static BinSignature? Read(byte[] file, byte[] blob, int checksum, int directory, int start, int size)
    {
        var cms = new SignedCms();
        cms.Decode(blob);
        var signer = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0] : null;
        if (signer?.Certificate is not { } cert) return null;
        bool? intact = null;
        var algorithm = "";
        if (Digest(cms.ContentInfo.Content) is var (oid, signed))
        {
            algorithm = oid switch { "2.16.840.1.101.3.4.2.1" => "SHA256", "2.16.840.1.101.3.4.2.2" => "SHA384", "2.16.840.1.101.3.4.2.3" => "SHA512", "1.3.14.3.2.26" => "SHA1", "1.2.840.113549.2.5" => "MD5", _ => oid };
            if (algorithm != oid)
            {
                using var h = IncrementalHash.CreateHash(new HashAlgorithmName(algorithm));
                h.AppendData(file, 0, checksum);
                h.AppendData(file, checksum + 4, directory - checksum - 4);
                h.AppendData(file, directory + 8, start - directory - 8);
                h.AppendData(file, start + size, file.Length - start - size);
                intact = h.GetHashAndReset().AsSpan().SequenceEqual(signed);
                if (intact == true) try { cms.CheckSignature(true); } catch (CryptographicException) { intact = false; }
            }
        }
        return new(Common(cert.Subject), Common(cert.Issuer), cert.Thumbprint.ToLowerInvariant(), cert.NotBefore.ToUniversalTime(), cert.NotAfter.ToUniversalTime(), algorithm, intact, null);
    }

    /// <summary>SpcIndirectDataContent ::= { data, messageDigest { algorithm, digest } }</summary>
    static (string Oid, byte[] Hash)? Digest(byte[] content)
    {
        try
        {
            var all = new AsnReader(content, AsnEncodingRules.BER).ReadSequence();
            if (all.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.ObjectIdentifier))) return null;
            all.ReadEncodedValue();
            var info = all.ReadSequence();
            return (info.ReadSequence().ReadObjectIdentifier(), info.ReadOctetString());
        }
        catch (AsnContentException) { return null; }
    }

    static string Common(string name)
    {
        var part = new System.Security.Cryptography.X509Certificates.X500DistinguishedName(name).EnumerateRelativeDistinguishedNames()
            .Where(x => !x.HasMultipleElements && x.GetSingleElementType().Value is "2.5.4.3" or "2.5.4.10").OrderBy(x => x.GetSingleElementType().Value == "2.5.4.3" ? 0 : 1).FirstOrDefault();
        return Binary.Clean(part?.GetSingleElementValue() ?? name);
    }

    /// <summary>Does Windows accept the chain of certificates? Local only: no revocation list is downloaded, no window is shown.</summary>
    public static bool? Trusted(string path)
    {
        var file = new FileInfoW { Size = (uint)Marshal.SizeOf<FileInfoW>(), Path = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfoW>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2 /* none */, Revocation = 0, Choice = 1 /* file */, File = pFile,
                State = 0, Flags = 0x1000 /* cache only */ | 0x10 /* no revocation */,
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { Marshal.DestroyStructure<FileInfoW>(pFile); Marshal.FreeHGlobal(pFile); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoW { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData { public uint Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Choice; public IntPtr File; public uint State; public IntPtr StateData, Url; public uint Flags, Context; public IntPtr Settings; }
    [DllImport("wintrust.dll", ExactSpelling = true)] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
