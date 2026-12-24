using Curia.Canon.Unicode;

namespace Curia.Client.Cli;

/// <summary>Errata G164, R11.182: which commands run on a host whose normalizer is absent or older than Unicode 10.0.</summary>
internal static class HostCheck
{
    /// <summary>
    /// Whether <paramref name="command"/> is refused. The list is of the commands that sign nothing and check no signature; every other one is refused, so a command added later is refused until it is listed here.
    /// </summary>
    internal static bool Refuses(string command, Func<string, string>? nfc = null) =>
        command is not ("whoami" or "agents" or "acts" or "boards" or "contract") && !HostNormalization.Normalizes(nfc);
}
