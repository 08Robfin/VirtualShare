using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace SharePrototype;

internal static class NativeSignature
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct FileInfo
    { public uint size; [MarshalAs(UnmanagedType.LPWStr)] public string path; public IntPtr file, knownSubject; }
    [StructLayout(LayoutKind.Sequential)] struct TrustData
    {
        public uint size;
        public IntPtr policy, sip;
        public uint uiChoice, revocationChecks, unionChoice;
        public IntPtr file;
        public uint stateAction;
        public IntPtr stateData, url;
        public uint providerFlags, uiContext;
        public IntPtr signatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
    internal static void VerifyMicrosoftInstaller(string path)
    {
        var info = new FileInfo { size = (uint)Marshal.SizeOf<FileInfo>(), path = Path.GetFullPath(path) };
        IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            var data = new TrustData { size = (uint)Marshal.SizeOf<TrustData>(), uiChoice = 2, unionChoice = 1, file = pointer };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            int status = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            if (status != 0) throw new InvalidOperationException("The Microsoft runtime installer failed Windows signature verification. Download it again.");
#pragma warning disable SYSLIB0057
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            if (!certificate.Subject.Contains("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The runtime installer was not signed by Microsoft Corporation.");
        }
        finally { Marshal.DestroyStructure<FileInfo>(pointer); Marshal.FreeHGlobal(pointer); }
    }
}
