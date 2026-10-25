using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Tropicast.Station.Core;
using Tropicast.Station.Core.Profiles;

namespace Tropicast.Station.Infrastructure;

/// <summary>Native credential stores. Linux uses libsecret's secret-tool with secrets on stdin only.</summary>
public sealed partial class OsSecretStore : ISecretStore
{
    public Task<string?> GetAsync(Guid profileId, CancellationToken cancellationToken = default)
        => ExecuteAsync(profileId, null, Operation.Get, cancellationToken);

    public async Task SetAsync(Guid profileId, string password, CancellationToken cancellationToken = default)
    {
        if (!ProfileValidator.IsValidPassword(password))
        {
            throw new ArgumentException("Invalid password.", nameof(password));
        }

        await ExecuteAsync(profileId, password, Operation.Set, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid profileId, CancellationToken cancellationToken = default)
        => await ExecuteAsync(profileId, null, Operation.Delete, cancellationToken).ConfigureAwait(false);

    private static Task<string?> ExecuteAsync(Guid id, string? password, Operation operation, CancellationToken cancellationToken)
    {
        var key = $"Tropicast.Station/{id:D}";
        if (OperatingSystem.IsLinux())
        {
            return LinuxAsync(key, password, operation, cancellationToken);
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows())
            {
                return Windows(key, password, operation);
            }

            if (OperatingSystem.IsMacOS())
            {
                return Mac(key, password, operation);
            }

            throw new SecretStoreException("No secure credential store is supported on this OS.");
        }, cancellationToken);
    }

    private static async Task<string?> LinuxAsync(string key, string? password, Operation operation, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(SystemCommand.Resolve("secret-tool"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(operation switch { Operation.Get => "lookup", Operation.Set => "store", _ => "clear" });
        if (operation == Operation.Set)
        {
            start.ArgumentList.Add("--label=Tropicast Station source password");
        }

        start.ArgumentList.Add("application");
        start.ArgumentList.Add("Tropicast.Station");
        start.ArgumentList.Add("profile");
        start.ArgumentList.Add(key);
        using var process = new Process { StartInfo = start };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var started = false;
        try
        {
            process.Start();
            started = true;
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var error = process.StandardError.ReadToEndAsync(deadline.Token);
            if (password is not null)
            {
                await process.StandardInput.WriteAsync(password.AsMemory(), deadline.Token).ConfigureAwait(false);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var stderr = await error.ConfigureAwait(false);
            var result = await output.ConfigureAwait(false);
            if (process.ExitCode == 0)
            {
                return operation == Operation.Get ? result.TrimEnd('\r', '\n') : null;
            }

            if (process.ExitCode == 1 && stderr.Length == 0 && operation != Operation.Set)
            {
                return null; // libsecret reports "not found" with exit 1 and no diagnostic.
            }

            throw new SecretStoreException("libsecret could not access the keyring. Unlock it and retry.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new SecretStoreException("Install libsecret's secret-tool and run an unlocked Secret Service keyring (e.g. GNOME Keyring).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SecretStoreException("The keyring did not respond within 60 seconds. Unlock it and retry.");
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Windows Credential Manager calls: run on Windows only (GitHub's Windows tests).")]
    private static string? Windows(string key, string? password, Operation operation)
    {
        if (operation == Operation.Get)
        {
            if (!Native.CredRead(key, 1, 0, out var pointer))
            {
                if (Marshal.GetLastWin32Error() == 1168)
                {
                    return null;
                }

                throw new SecretStoreException("Windows Credential Manager refused access.");
            }

            try
            {
                var credential = Marshal.PtrToStructure<Native.Credential>(pointer);
                return Marshal.PtrToStringUni(credential.Blob, (int)credential.BlobSize / 2);
            }
            finally
            {
                Native.CredFree(pointer);
            }
        }

        if (operation == Operation.Delete)
        {
            if (!Native.CredDelete(key, 1, 0) && Marshal.GetLastWin32Error() != 1168)
            {
                throw new SecretStoreException("Windows Credential Manager could not delete the password.");
            }

            return null;
        }

        var blob = Marshal.StringToCoTaskMemUni(password!);
        var target = Marshal.StringToCoTaskMemUni(key);
        var userName = Marshal.StringToCoTaskMemUni("source");
        try
        {
            var credential = new Native.Credential
            {
                Type = 1,
                TargetName = target,
                BlobSize = (uint)(password!.Length * 2),
                Blob = blob,
                Persist = 2,
                UserName = userName,
            };
            if (!Native.CredWrite(in credential, 0))
            {
                throw new SecretStoreException("Windows Credential Manager could not save the password.");
            }
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
            Marshal.FreeCoTaskMem(target);
            Marshal.FreeCoTaskMem(userName);
        }

        return null;
    }

    [ExcludeFromCodeCoverage(Justification = "macOS Keychain calls: run on macOS only (GitHub's macOS tests).")]
    private static string? Mac(string key, string? password, Operation operation)
    {
        var service = Encoding.UTF8.GetBytes("Tropicast.Station");
        var account = Encoding.UTF8.GetBytes(key);
        var status = Native.SecKeychainFindGenericPassword(IntPtr.Zero, (uint)service.Length, service,
            (uint)account.Length, account, out var length, out var data, out var item);
        if (status != 0 && status != -25300)
        {
            throw new SecretStoreException("macOS Keychain refused access. Unlock the login keychain and retry.");
        }

        try
        {
            if (operation == Operation.Get)
            {
                return status == -25300 ? null : Marshal.PtrToStringUTF8(data, (int)length);
            }

            if (operation == Operation.Delete)
            {
                if (status == 0 && Native.SecKeychainItemDelete(item) != 0)
                {
                    throw new SecretStoreException("macOS Keychain could not delete the password.");
                }

                return null;
            }

            var bytes = Encoding.UTF8.GetBytes(password!);
            try
            {
                var result = status == 0
                    ? Native.SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)bytes.Length, bytes)
                    : Native.SecKeychainAddGenericPassword(IntPtr.Zero, (uint)service.Length, service,
                        (uint)account.Length, account, (uint)bytes.Length, bytes, IntPtr.Zero);
                if (result != 0)
                {
                    throw new SecretStoreException("macOS Keychain could not save the password.");
                }
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
            }

            return null;
        }
        finally
        {
            if (status == 0)
            {
                _ = Native.SecKeychainItemFreeContent(IntPtr.Zero, data);
                Native.CFRelease(item);
            }
        }
    }

    private enum Operation { Get, Set, Delete }

    [ExcludeFromCodeCoverage(Justification = "P/Invoke declarations of the OS credential stores.")]
    private static partial class Native
    {
        /// <summary>CREDENTIALW, blittable for LibraryImport: the strings are UTF-16 pointers the caller allocates.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Credential
        {
            internal uint Flags;
            internal uint Type;
            internal IntPtr TargetName;
            internal IntPtr Comment;
            internal long LastWritten;
            internal uint BlobSize;
            internal IntPtr Blob;
            internal uint Persist;
            internal uint AttributeCount;
            internal IntPtr Attributes;
            internal IntPtr TargetAlias;
            internal IntPtr UserName;
        }

        [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CredRead(string target, uint type, uint flags, out IntPtr credential);

        [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CredWrite(in Credential credential, uint flags);

        [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CredDelete(string target, uint type, uint flags);

        [LibraryImport("advapi32.dll")]
        internal static partial void CredFree(IntPtr credential);

        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        [LibraryImport(Security)]
        internal static partial int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, [In] byte[] service,
            uint accountLength, [In] byte[] account, out uint passwordLength, out IntPtr password, out IntPtr item);

        [LibraryImport(Security)]
        internal static partial int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, [In] byte[] service,
            uint accountLength, [In] byte[] account, uint passwordLength, [In] byte[] password, IntPtr item);

        [LibraryImport(Security)]
        internal static partial int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length, [In] byte[] data);

        [LibraryImport(Security)]
        internal static partial int SecKeychainItemDelete(IntPtr item);

        [LibraryImport(Security)]
        internal static partial int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

        [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        internal static partial void CFRelease(IntPtr item);
    }
}
