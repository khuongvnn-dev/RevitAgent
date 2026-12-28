using System.Security.Cryptography;
using System.Text;

namespace RevitAgent.Core.Config;

/// <summary>
/// Proof that a settings file in plain text was written by RevitAgent: a second file next to it with the SHA-256 of its content,
/// encrypted with DPAPI for this Windows user. Without it, whatever can save a file under a chosen name, such as a file dialog of Revit
/// that an AI fills in, could change the limits of the owner. A program that runs as this user can make a seal too: this is no
/// protection against an AI that has a shell of its own.
/// </summary>
public static class OwnerSeal
{
    public const string Extension = ".seal";

    /// <summary>Its presence says that the files of an older version were sealed once: from then on a file without a seal is not believed.</summary>
    public const string StartedFile = "owner-seal.v1";

    private static readonly string[] Files = { RunStore.RunStoreOptions.FileName, Revit.AddinAllowlist.FileName, Schedule.ScheduleConfigStore.ConfigFileName, Notify.TelegramConfigStore.JsonFileName };

    /// <summary>At the start of every gateway: the first one with seals accepts the settings that are there now, once.</summary>
    public static void Start(string configDir)
    {
        var started = Path.Combine(configDir, StartedFile);
        try
        {
            if (File.Exists(started))
            {
                return;
            }

            Directory.CreateDirectory(configDir);
            foreach (var file in Files.Select(f => Path.Combine(configDir, f)).Where(File.Exists))
            {
                Write(file);
            }

            File.WriteAllText(started, "Settings files in this folder carry a seal (.seal). Change them in the dashboard; a file changed by hand is not used.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // Not writable: the next start tries again.
        }
    }

    public static void Write(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.WriteAllBytes(path + Extension, ProtectedData.Protect(SHA256.HashData(File.ReadAllBytes(path)), Entropy(path), DataProtectionScope.CurrentUser));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(50); // another process may be reading the file or its seal
            }
        }
    }

    public static bool IsGenuine(string path)
    {
        Start(Path.GetDirectoryName(Path.GetFullPath(path))!);
        for (var attempt = 0; File.Exists(path + Extension); attempt++)
        {
            try
            {
                var known = ProtectedData.Unprotect(File.ReadAllBytes(path + Extension), Entropy(path), DataProtectionScope.CurrentUser);
                if (CryptographicOperations.FixedTimeEquals(known, SHA256.HashData(File.ReadAllBytes(path))))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
            }

            if (attempt >= 3)
            {
                return false;
            }

            Thread.Sleep(40); // the dashboard may be between the file and its seal
        }

        return false;
    }

    private static byte[] Entropy(string path) => Encoding.UTF8.GetBytes("RevitAgent.OwnerSeal|" + Path.GetFullPath(path).ToUpperInvariant());
}
