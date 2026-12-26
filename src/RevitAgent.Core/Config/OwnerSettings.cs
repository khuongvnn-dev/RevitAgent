using System.IO;
using System.Security.Cryptography;
using RevitAgent.Core.Policy;

namespace RevitAgent.Core.Config;

/// <summary>
/// The owner's settings for a gateway that runs without the dashboard (the Shim, headless): the same rights and the same closed
/// gate. Without them such a gateway ran with every right, whatever the owner had set (found 2026-12-25).
/// </summary>
public static class OwnerSettings
{
    public const string GateClosed =
        "The owner closed RevitAgent's AI gate. Ask the owner to open it in the dashboard, page Now, then connect again. Do not start the gateway another way.";

    public const string Unreadable =
        "RevitAgent's settings file cannot be read, so the owner's limits for AI are unknown and no AI may work. Ask the owner to start RevitAgent and to open the AI gate there.";

    private const int Tries = 3;

    /// <summary>Null, with the reason in <paramref name="refusal"/>, when no AI may work. A file that does not exist yet gives the defaults.</summary>
    public static AppConfig? Read(AgentPaths paths, out string? refusal)
    {
        var file = new EncryptedConfigManager(paths);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var config = file.LoadConfig();
                refusal = config.GateClosed ? GateClosed : null;
                return config.GateClosed ? null : config;
            }
            catch (Exception ex) when (attempt < Tries && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200); // the dashboard may be writing it
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                refusal = Unreadable;
                return null;
            }
        }
    }

    /// <summary>
    /// Follows the file while such a gateway runs: changed rights count from the next call on. Ends with the reason when the
    /// owner closes the gate, because closing it has to cut off every AI, not only those of the dashboard.
    /// </summary>
    public static async Task<string> FollowAsync(AgentPaths paths, GatewayPolicy policy, TimeSpan every, CancellationToken cancellationToken)
    {
        var path = new EncryptedConfigManager(paths).ConfigFilePath;
        var seen = default(DateTime); // the first look always reads: the owner may have saved after this gateway read the file at its start
        var had = File.Exists(path);
        while (true)
        {
            await Task.Delay(every, cancellationToken).ConfigureAwait(false);
            if (!File.Exists(path))
            {
                if (had)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false); // it may be replaced just now
                    if (!File.Exists(path))
                    {
                        return Unreadable; // a file that is gone must not give every right back
                    }
                }

                continue;
            }

            had = true;
            var written = File.GetLastWriteTimeUtc(path);
            if (written == seen)
            {
                continue;
            }

            seen = written;
            if (Read(paths, out var refusal) is not { } config)
            {
                return refusal!;
            }

            GatewayPolicySettings.Apply(config, policy);
        }
    }
}
