namespace FHUCDownloader;

/// <summary>
/// Ubisoft Connect ownership, for players who own For Honor on Ubisoft Connect but not on Steam. Nothing is looked up here
/// yet: who says so is let through. The Steam side (SteamEngine.OwnsForHonorAsync) checks the account.
/// </summary>
static class UbisoftOwnership
{
    public static Task<(bool Owned, string Message)> CheckAsync(System.Windows.Window owner) => Task.FromResult((true, ""));
}
