using System.Runtime.InteropServices;
using System.Text;

namespace Sts2Apple.GodotIosGame.Steam;

internal sealed record SteamCredentials(string AccountName, string RefreshToken, string GuardData);

internal static class SteamCredentialStore
{
    private const string HostNativeLibrary = "sts2_apple_host";
    private const int FormatVersion = 1;
    private const int MaxCredentialBytes = 1024 * 1024;

    static SteamCredentialStore()
    {
        // Godot loads the NativeAOT code from aot2.framework, while the
        // Keychain bridge is compiled into the main iOS executable. NativeAOT
        // cannot load the app executable as a normal dylib, so map this
        // launcher's private logical library name to the entry-point module.
        NativeLibrary.SetDllImportResolver(
            typeof(SteamCredentialStore).Assembly,
            static (libraryName, _, _) => libraryName == HostNativeLibrary
                ? NativeLibrary.GetMainProgramHandle()
                : IntPtr.Zero
        );
    }

    public static SteamCredentials? Load()
    {
        try
        {
            var length = KeychainGetLength(IntPtr.Zero, 0);
            if (length <= 0 || length > MaxCredentialBytes)
                return null;

            var data = new byte[length];
            var read = KeychainGet(data, data.Length);
            if (read != length)
                throw new InvalidDataException($"Keychain 길이가 올바르지 않습니다: {read}/{length}");

            using var stream = new MemoryStream(data, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
            if (reader.ReadInt32() != FormatVersion)
                return null;

            var credentials = new SteamCredentials(
                reader.ReadString(),
                reader.ReadString(),
                reader.ReadString()
            );
            return string.IsNullOrWhiteSpace(credentials.AccountName)
                || string.IsNullOrWhiteSpace(credentials.RefreshToken)
                    ? null
                    : credentials;
        }
        catch (DllNotFoundException)
        {
            // Expected only in the optional macOS launcher UI preview.
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[Sts2Apple/Keychain] Load failed: {exception.Message}");
            return null;
        }
    }

    public static void Save(SteamCredentials credentials)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(FormatVersion);
            writer.Write(credentials.AccountName);
            writer.Write(credentials.RefreshToken);
            writer.Write(credentials.GuardData);
        }

        var data = stream.ToArray();
        if (data.Length > MaxCredentialBytes)
            throw new InvalidDataException("Steam 인증 데이터가 비정상적으로 큽니다.");

        var status = KeychainSet(data, data.Length);
        if (status != 0)
            throw new InvalidOperationException($"iOS Keychain 저장 실패: {status}");
    }

    public static void Clear()
    {
        var status = KeychainDelete();
        // errSecItemNotFound (-25300) is equivalent to a successful clear.
        if (status != 0 && status != -25300)
            throw new InvalidOperationException($"iOS Keychain 삭제 실패: {status}");
    }

    [DllImport(HostNativeLibrary, EntryPoint = "sts2_apple_keychain_set")]
    private static extern int KeychainSet([In] byte[] data, int length);

    [DllImport(HostNativeLibrary, EntryPoint = "sts2_apple_keychain_get")]
    private static extern int KeychainGetLength(IntPtr data, int capacity);

    [DllImport(HostNativeLibrary, EntryPoint = "sts2_apple_keychain_get")]
    private static extern int KeychainGet([Out] byte[] data, int capacity);

    [DllImport(HostNativeLibrary, EntryPoint = "sts2_apple_keychain_delete")]
    private static extern int KeychainDelete();
}
