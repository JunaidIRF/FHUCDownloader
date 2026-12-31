using SteamKit2.Authentication;

namespace FHUCDownloader;

/// <summary>Steam Guard prompts shown in the window instead of the console.</summary>
sealed class GuiAuthenticator : IAuthenticator
{
    /// <summary>(isEmail, emailAddress, previousWasWrong) -> code typed by the user (null = cancelled).</summary>
    public Func<bool, string, bool, Task<string>> AskCode;
    /// <summary>Shown while Steam waits for the approval in the Steam Mobile App.</summary>
    public Action ShowPhoneApproval;
    /// <summary>true = ask for a code instead of waiting for the phone approval.</summary>
    public bool PreferCode;

    public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect) =>
        AskCode(false, null, previousCodeWasIncorrect);

    public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) =>
        AskCode(true, email, previousCodeWasIncorrect);

    public Task<bool> AcceptDeviceConfirmationAsync()
    {
        if (PreferCode) return Task.FromResult(false);
        ShowPhoneApproval?.Invoke();
        return Task.FromResult(true);
    }
}
