// Windows-only helper. Neither credentials nor computer identifiers go on the command line.
using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

internal static class Device {
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern uint GetSystemFirmwareTable(uint provider, uint id, [Out] byte[] buffer, uint length);

    // Include the system UUID when present. A cloned system disk can have the same
    // MachineGuid and DPAPI keys, but the VM/hardware can still have a new UUID.
    static string SystemUuid() {
        const uint rsmb = 0x52534d42;
        uint n = GetSystemFirmwareTable(rsmb, 0, null, 0);
        if (n < 12 || n > 4194304) return "";
        byte[] b = new byte[n];
        if (GetSystemFirmwareTable(rsmb, 0, b, n) != n) return "";
        for (int p = 8; p + 4 <= n && b[p] != 127;) {
            int len = b[p+1];
            if (len < 4 || p+len > n) break;
            if (b[p] == 1 && len >= 24) return Convert.ToBase64String(b, p+8, 16);
            p += len;
            while (p+1 < n && (b[p] != 0 || b[p+1] != 0)) p++;
            p += 2;
        }
        return "";
    }
    static int Main(string[] args) {
        try {
            if (args.Length != 1) return 1;
            if (args[0]=="secret-seal" || args[0]=="secret-open") {
                byte[] clear = Convert.FromBase64String(Console.ReadLine());
                if (clear.Length < 8 || clear.Length > 8192) return 1;
                byte[] purpose = Encoding.UTF8.GetBytes("Pictelier/Windows/app-secret/v1");
                byte[] result = null;
                try {
                    result = args[0]=="secret-seal" ? ProtectedData.Protect(clear,purpose,DataProtectionScope.CurrentUser)
                        : ProtectedData.Unprotect(clear,purpose,DataProtectionScope.CurrentUser);
                    Console.WriteLine(Convert.ToBase64String(result));
                    return 0;
                } catch (CryptographicException) { return 3; }
                finally { Array.Clear(clear,0,clear.Length); if(result!=null) Array.Clear(result,0,result.Length); }
            }
            if (args[0]!="seal" && args[0]!="open") return 1;
            string guid = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string;
            if (String.IsNullOrEmpty(guid)) return 2;
            byte[] entropy;
            using (var hash = SHA256.Create()) {
                entropy = hash.ComputeHash(Encoding.UTF8.GetBytes("Pictelier/Windows/identity/v1:" + guid + ":" + SystemUuid()));
            }
            byte[] input = Convert.FromBase64String(Console.ReadLine());
            if (input.Length < 16 || input.Length > 8192) return 1;
            byte[] output;
            if (args[0]=="seal") output = ProtectedData.Protect(input, entropy, DataProtectionScope.LocalMachine);
            else {
                try { output = ProtectedData.Unprotect(input, entropy, DataProtectionScope.LocalMachine); }
                catch (CryptographicException) { return 3; }
            }
            Console.WriteLine(Convert.ToBase64String(output));
            Array.Clear(output,0,output.Length);
            return 0;
        } catch { return 2; }
    }
}
