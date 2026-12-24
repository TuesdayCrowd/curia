namespace Curia.Client.Tests;

/// <summary>A profile with a name, for the pages that print a command acting as it (errata G162).</summary>
internal static class TestProfiles
{
    internal static AgentProfile Named(string slug) => new(slug, "urn:curia:agent:" + slug, slug + "-1", "ES256", new Uri("http://forum.test"));
}
