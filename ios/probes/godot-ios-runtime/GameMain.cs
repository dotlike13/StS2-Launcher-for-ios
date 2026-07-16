using System;
using System.Runtime.InteropServices;
using Godot;
using Godot.Bridge;
using Godot.NativeInterop;
using MegaCrit.Sts2.Core.Nodes;

namespace GodotPlugins.Game;

internal static class Main
{
    // The stock generator registers only the wrapper assembly. The original PCK
    // refers to scripts in sts2.dll, so register both assemblies after native
    // interop has been initialized.
    [UnmanagedCallersOnly(EntryPoint = "godotsharp_game_main_init")]
    private static godot_bool InitializeFromGameProject(
        IntPtr godotDllHandle,
        IntPtr outManagedCallbacks,
        IntPtr unmanagedCallbacks,
        int unmanagedCallbacksSize
    )
    {
        try
        {
            DllImportResolver resolver = new GodotDllImportResolver(godotDllHandle).OnResolveDllImport;
            NativeLibrary.SetDllImportResolver(typeof(GodotObject).Assembly, resolver);

            NativeFuncs.Initialize(unmanagedCallbacks, unmanagedCallbacksSize);
            ManagedCallbacks.Create(outManagedCallbacks);

            ScriptManagerBridge.LookupScriptsInAssembly(typeof(NGame).Assembly);
            ScriptManagerBridge.LookupScriptsInAssembly(typeof(Main).Assembly);

            return godot_bool.True;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return godot_bool.False;
        }
    }
}
