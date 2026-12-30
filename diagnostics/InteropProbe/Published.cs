using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

internal static class Published
{
    const BindingFlags Methods = BindingFlags.Static | BindingFlags.NonPublic;
    public static void Check(nint shim, string path)
    {
        var app = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
        NativeLibrary.SetDllImportResolver(app, (name, _, _) => name == "user32.dll" ? shim : 0);
        var native = app.GetType("ConText.Native", true)!;
        object? Call(string name, params object?[] values) => native.GetMethods(Methods)
            .Single(m => m.Name == name && m.GetParameters().Length == values.Length).Invoke(null, values);
        Call("CheckAbi");
        var data = new ushort[8];
        if ((int)Call("Translate", 90u, 44u, new byte[256], data, (nint)0x419)! != 1 || data[0] != 0x44f) throw new Exception("translate");
        var target = Call("Current");
        var mode = Marshal.GetDelegateForFunctionPointer<Mode>(NativeLibrary.GetExport(shim,"Scenario"));
        var calls = Marshal.GetDelegateForFunctionPointer<Count>(NativeLibrary.GetExport(shim,"Calls"));
        for (int i=0; i<=4; i++)
        {
            mode(i);
            Func<bool> valid = () => i != 4;
            if ((bool)Call("Send",target,3,"я",0,valid)! != (i == 0) || calls() != (i is 0 or 3 ? 1 : 0))
                throw new Exception($"input case {i}");
        }
        // Seven accepted events stop at Ctrl-down. The eighth queues V-down,
        // so an incomplete packet can already cause the target to paste.
        for (int i = 5; i <= 7; ++i)
        {
            mode(i);
            object?[] parameters = [target, 3, null, 0, (Func<bool>)(() => true), false];
            bool complete = (bool)Call("Send", parameters)!;
            if (complete != (i == 7) || (bool)parameters[5]! != (i >= 6) || calls() != 1)
                throw new Exception($"clipboard case {i}");
        }
        Console.WriteLine("PASS Ctrl+V partial before and after V-down, full packet, no retry");
        Console.WriteLine($"PASS published {app.GetName().Name} {app.GetName().Version}, UTF-16, INPUT payload, window/focus change, partial send, stale operation (simulated Win32)");
    }
    delegate void Mode(int mode);
    delegate int Count();
}
