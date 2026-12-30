using System.Runtime.InteropServices;
using ConText;
if (!OperatingSystem.IsLinux()) return 2;
var shim = NativeLibrary.Load(Path.GetFullPath(args[0]));
NativeLibrary.SetDllImportResolver(typeof(Native).Assembly,
    (name, _, _) => name is "user32.dll" or "abi-test" ? shim : 0);

Native.CheckAbi();
var before = new char[8];
var state = new byte[256];
var n = Legacy.ToUnicodeEx(0x5A,44,state,before,8,4,0x419);
Console.WriteLine($"Original signature: n={n}, expected U+044F, got U+{(int)before[0]:X4}, second unit U+{(int)before[1]:X4}");
if (n != 1 || before[0] == '\u044f') return 1;
var output = new ushort[8];
n = Native.Translate(0x5A,44,state,output,0x419);
Console.WriteLine($"Fixed signature: n={n}, expected U+044F, got U+{output[0]:X4}");
if (n != 1 || output[0] != 0x44f) return 1;
for (int i=0; i<100000; ++i)
{
    if (Native.Translate(0x42,0,state,output,0x419) != 8) return 1;
    for (int j=0;j<8;++j) if (output[j] != 0x410+j) return 1;
}
Console.WriteLine("PASS 100000 full buffers (8 UTF-16 units), flags=4, scan fallback");
var t = new KeyTranslator();
t.Start();
if (!t.TryRead(65,0,0x409,out var c) || c != 'a') return 1;
t.Toggle(20,true); t.Toggle(20,true); t.Toggle(20,false);
if (!t.TryRead(65,0,0x409,out c) || c != 'A') return 1;
foreach (char vk in "VPN")
    if (!t.TryRead(vk,0,0x409,out c) || c != vk) return 1;
Console.WriteLine("PASS VPN via simulated Caps Lock, EN");
if (!t.TryRead(65,0,0x419,out c) || c != 'ф') return 1;
if (t.TryRead(0xDF,1,0x409,out _) || t.TryRead(65,1,0x409,out _) || t.TryRead(69,1,0x409,out _)) return 1;
Console.WriteLine("PASS synthetic HKL, Caps repeat, dead-key and surrogate handling");
if (args.Length > 1) Published.Check(shim, args[1]);
return 0;
static class Legacy
{
    // Test substitute ONLY. Never bind this declaration to a Windows library.
    [DllImport("abi-test")] internal static extern int ToUnicodeEx(uint key, uint scan, byte[] state, [Out] char[] chars, int size, uint flags, nint layout);
}
