namespace CampaignLoom.Tests;

/// <summary>
/// Every test runs on Linux. One that could turn out differently on another system runs there too, with <c>[Trait(Also.On, Also.Windows)]</c>,
/// <c>[Trait(Also.On, Also.Mac)]</c> or both: see "Tests on each system" in DESIGN.md for which tests need that, and tests.yml for how they are picked.
/// </summary>
internal static class Also
{
    public const string On = "AlsoOn", Windows = "Windows", Mac = "Mac";
}
