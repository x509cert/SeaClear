using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiveClear.App;

internal enum LlmProvider { OpenAI, Claude, xAI, Gemini }

internal enum YouTubePrivacy { Unlisted, Private, Public }

internal sealed record YouTubeConnectionSettings(
    string ClientId = "",
    string ClientSecret = "",
    string RefreshToken = "",
    string ChannelTitle = "",
    YouTubePrivacy DefaultPrivacy = YouTubePrivacy.Unlisted,
    string DefaultDescription = "",
    string DefaultTags = "",
    string AccountEmail = "")
{
    internal bool HasOAuthClient => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
    internal bool IsSignedIn => HasOAuthClient && !string.IsNullOrWhiteSpace(RefreshToken);

    internal string AccountLabel
    {
        get
        {
            string channel = string.IsNullOrWhiteSpace(ChannelTitle) ? "Connected YouTube account" : ChannelTitle.Trim();
            return string.IsNullOrWhiteSpace(AccountEmail) ? channel : $"{channel} ({AccountEmail.Trim()})";
        }
    }

    internal void Validate(bool requireClient = false, bool requireSignIn = false)
    {
        ValidateSingleLine(ClientId, "Google OAuth Client ID");
        ValidateSingleLine(ClientSecret, "Google OAuth Client Secret");
        ValidateSingleLine(RefreshToken, "YouTube refresh token");
        ValidateSingleLine(ChannelTitle, "YouTube channel title");
        ValidateSingleLine(AccountEmail, "YouTube account email");
        ValidateSingleLine(DefaultTags, "Default YouTube tags");
        if (DefaultDescription is null)
            throw new ArgumentException("Default YouTube description cannot be null.");
        if (!Enum.IsDefined(DefaultPrivacy))
            throw new ArgumentException("Select Unlisted, Private, or Public.");
        if (requireClient && !HasOAuthClient)
            throw new ArgumentException("Enter your Google OAuth Client ID and Client Secret first.");
        if (requireSignIn && !IsSignedIn)
            throw new ArgumentException("Sign in to YouTube before uploading.");
    }

    internal YouTubeUploadMetadata CreateDefaultMetadata(string videoPath)
    {
        string rawTitle = System.IO.Path.GetFileNameWithoutExtension(videoPath).Trim();
        string title = rawTitle.Length <= YouTubeUploadMetadata.MaxTitleLength
            ? rawTitle
            : rawTitle[..YouTubeUploadMetadata.MaxTitleLength];
        if (title.Length == 0)
            title = "SeaClear video";
        return new YouTubeUploadMetadata(
            title,
            DefaultDescription.Trim(),
            YouTubeUploadMetadata.ParseTags(DefaultTags),
            DefaultPrivacy,
            MadeForKids: false);
    }

    private static void ValidateSingleLine(string value, string name)
    {
        if (value is null || value.Contains('\r') || value.Contains('\n'))
            throw new ArgumentException($"{name} must be a single line.");
    }
}

internal sealed record LlmBrowserAccount(string? ChatGptId = null, GeminiGrant? Gemini = null,
    string? ClaudeCli = null);

internal sealed record LlmConnectionProfile(string Uri, string Model, string AccessKey, bool? ConnectionVerified = null,
    LlmBrowserAccount? Account = null)
{
    internal LlmConnectionProfile WithoutCredentials() => this with { AccessKey = "", Account = null, ConnectionVerified = null };

    internal static LlmConnectionProfile Default(LlmProvider provider) => provider switch
    {
        LlmProvider.OpenAI => new("https://api.openai.com/v1/responses", "gpt-6-luna", ""),
        LlmProvider.Claude => new("https://api.anthropic.com/v1/messages", "claude-open-5-5", ""),
        LlmProvider.xAI => new("https://api.x.ai/v1/responses", "grok-4-fast", ""),
        LlmProvider.Gemini => new("https://generativelanguage.googleapis.com/v1/interactions", "gemini-4-argon", ""),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    internal System.Uri Validate(LlmProvider provider, bool requireKey)
    {
        if (!System.Uri.TryCreate(Uri, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != System.Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("Enter a complete HTTPS API URI without embedded credentials or a fragment.");
        if (string.IsNullOrWhiteSpace(Model))
            throw new ArgumentException("Enter a model ID.");
        if (Account is not null)
        {
            if (!string.Equals(Uri, Default(provider).Uri, StringComparison.Ordinal))
                throw new ArgumentException("Browser sign-in requires the provider's official API URI.");
            bool valid = provider switch
            {
                LlmProvider.OpenAI => !string.IsNullOrWhiteSpace(Account.ChatGptId),
                LlmProvider.Claude => !string.IsNullOrWhiteSpace(Account.ClaudeCli) && Path.IsPathFullyQualified(Account.ClaudeCli),
                LlmProvider.Gemini => Account.Gemini is { } g && !string.IsNullOrWhiteSpace(g.RefreshToken)
                    && !string.IsNullOrWhiteSpace(g.ClientSecret) && !string.IsNullOrWhiteSpace(g.ClientId)
                    && !string.IsNullOrWhiteSpace(g.ProjectId) && g.ProjectId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'),
                _ => false
            };
            if (!valid)
                throw new ArgumentException("This profile has no valid browser connection. Sign in again or use an API key.");
        }
        else if (requireKey && string.IsNullOrWhiteSpace(AccessKey))
            throw new ArgumentException("Sign in or enter an API key before testing.");
        if (AccessKey is null || AccessKey.Contains('\r') || AccessKey.Contains('\n'))
            throw new ArgumentException("The access key must be a single line.");
        return endpoint;
    }
}

internal sealed record LlmConnectionSettings
{
    public LlmProvider SelectedProvider { get; init; } = LlmProvider.OpenAI;
    public LlmConnectionProfile OpenAI { get; init; } = LlmConnectionProfile.Default(LlmProvider.OpenAI);
    public LlmConnectionProfile Claude { get; init; } = LlmConnectionProfile.Default(LlmProvider.Claude);
    public LlmConnectionProfile XAI { get; init; } = LlmConnectionProfile.Default(LlmProvider.xAI);
    public LlmConnectionProfile Gemini { get; init; } = LlmConnectionProfile.Default(LlmProvider.Gemini);
    public YouTubeConnectionSettings YouTube { get; init; } = new();
    public ExportDefaultSettings Export { get; init; } = new();
    public GeneralSettings General { get; init; } = new();
    public AdvancedSettings Advanced { get; init; } = new();
    public string[] MarineLifeLocations { get; init; } = [];

    internal LlmConnectionProfile Profile(LlmProvider provider) => provider switch
    {
        LlmProvider.OpenAI => OpenAI,
        LlmProvider.Claude => Claude,
        LlmProvider.xAI => XAI,
        LlmProvider.Gemini => Gemini,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    internal LlmConnectionSettings WithProfile(LlmProvider provider, LlmConnectionProfile profile) => provider switch
    {
        LlmProvider.OpenAI => this with { OpenAI = profile },
        LlmProvider.Claude => this with { Claude = profile },
        LlmProvider.xAI => this with { XAI = profile },
        LlmProvider.Gemini => this with { Gemini = profile },
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    internal LlmProvider[] ConfiguredProviders()
    {
        bool Ready(LlmProvider provider)
        {
            try { Profile(provider).Validate(provider, requireKey: true); return true; }
            catch (ArgumentException) { return false; }
        }
        return Enum.GetValues<LlmProvider>().Where(Ready).ToArray();
    }

    internal LlmProvider[] RequestProviders()
    {
        var configured = ConfiguredProviders();
        var verified = configured.Where(provider => Profile(provider).ConnectionVerified == true).ToArray();
        if (verified.Length > 0)
            return verified;
        // Older configs have no test result; retain their selected connection until it is tested.
        return Profile(SelectedProvider).ConnectionVerified is null && configured.Contains(SelectedProvider) ? [SelectedProvider] : [];
    }
}

internal sealed class LlmConnectionStore(string? path = null)
{
    internal event Action? SettingsSaved;

    internal string FilePath { get; } = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeaClear", "config.json");

    private sealed record StoredProfile(string Uri, string Model, string EncryptedAccessKey, bool? ConnectionVerified = null,
        string? EncryptedAccount = null);
    private sealed record StoredYouTube(string ClientId, string EncryptedClientSecret, string EncryptedRefreshToken,
        string ChannelTitle = "", string DefaultPrivacy = "Unlisted",
        string DefaultDescription = "", string DefaultTags = "", string AccountEmail = "");
    private sealed record StoredSettings(string SelectedProvider, StoredProfile OpenAI, StoredProfile Claude,
        StoredProfile? XAI = null, StoredProfile? Gemini = null, StoredYouTube? YouTube = null,
        ExportDefaultSettings? Export = null, GeneralSettings? General = null, AdvancedSettings? Advanced = null,
        string[]? MarineLifeLocations = null);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal LlmConnectionSettings Load()
    {
        if (!File.Exists(FilePath))
            return new();
        var stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllBytes(FilePath), JsonOptions)
            ?? throw new InvalidDataException("The config file is empty.");
        var providerName = stored.SelectedProvider == "OpenRouter" ? nameof(LlmProvider.OpenAI) : stored.SelectedProvider;
        if (!Enum.TryParse<LlmProvider>(providerName, out var selected) || !Enum.IsDefined(selected)
            || stored.OpenAI is null || stored.Claude is null
            || (selected == LlmProvider.xAI && stored.XAI is null)
            || (selected == LlmProvider.Gemini && stored.Gemini is null))
            throw new InvalidDataException("The config file has invalid LLM profiles.");
        LlmConnectionProfile Read(LlmProvider provider, StoredProfile profile)
        {
            var account = string.IsNullOrEmpty(profile.EncryptedAccount) ? null :
                JsonSerializer.Deserialize<LlmBrowserAccount>(Unprotect(profile.EncryptedAccount)) ?? throw new InvalidDataException("Empty provider account.");
            var result = new LlmConnectionProfile(profile.Uri, profile.Model, Unprotect(profile.EncryptedAccessKey), profile.ConnectionVerified, account);
            result.Validate(provider, requireKey: false);
            return result;
        }
        YouTubeConnectionSettings ReadYouTube(StoredYouTube? youtube)
        {
            if (youtube is null)
                return new();
            if (!Enum.TryParse<YouTubePrivacy>(youtube.DefaultPrivacy, out var privacy) || !Enum.IsDefined(privacy))
                privacy = YouTubePrivacy.Unlisted;
            var result = new YouTubeConnectionSettings(
                youtube.ClientId ?? "",
                Unprotect(youtube.EncryptedClientSecret ?? ""),
                Unprotect(youtube.EncryptedRefreshToken ?? ""),
                youtube.ChannelTitle ?? "",
                privacy,
                youtube.DefaultDescription ?? "",
                youtube.DefaultTags ?? "",
                youtube.AccountEmail ?? "");
            result.Validate(requireClient: false, requireSignIn: false);
            return result;
        }
        var export = stored.Export ?? new();
        var general = stored.General ?? new();
        export.Validate();
        general.Validate();
        return new()
        {
            SelectedProvider = selected,
            OpenAI = Read(LlmProvider.OpenAI, stored.OpenAI),
            Claude = Read(LlmProvider.Claude, stored.Claude),
            XAI = stored.XAI is null ? LlmConnectionProfile.Default(LlmProvider.xAI) : Read(LlmProvider.xAI, stored.XAI),
            Gemini = stored.Gemini is null ? LlmConnectionProfile.Default(LlmProvider.Gemini) : Read(LlmProvider.Gemini, stored.Gemini),
            YouTube = ReadYouTube(stored.YouTube),
            Export = export,
            General = general,
            Advanced = stored.Advanced ?? new(),
            MarineLifeLocations = stored.MarineLifeLocations is { Length: > 0 } locations
                ? locations.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray()
                : []
        };
    }

    internal void Save(LlmConnectionSettings settings)
    {
        if (!Enum.IsDefined(settings.SelectedProvider))
            throw new ArgumentException("Select an AI provider from the list.");
        foreach (var provider in Enum.GetValues<LlmProvider>())
            settings.Profile(provider).Validate(provider, requireKey: false);
        settings.YouTube.Validate(requireClient: false, requireSignIn: false);
        settings.Export.Validate();
        settings.General.Validate();
        StoredProfile Write(LlmConnectionProfile profile) => new(profile.Uri.Trim(), profile.Model.Trim(), Protect(profile.AccessKey.Trim()),
            profile.ConnectionVerified, profile.Account is null ? null : Protect(JsonSerializer.Serialize(profile.Account)));
        var yt = settings.YouTube;
        var storedYouTube = new StoredYouTube(
            yt.ClientId.Trim(),
            Protect(yt.ClientSecret.Trim()),
            Protect(yt.RefreshToken.Trim()),
            yt.ChannelTitle.Trim(),
            yt.DefaultPrivacy.ToString(),
            yt.DefaultDescription.Trim(),
            yt.DefaultTags.Trim(),
            yt.AccountEmail.Trim());
        var stored = new StoredSettings(settings.SelectedProvider.ToString(), Write(settings.OpenAI), Write(settings.Claude),
            Write(settings.XAI), Write(settings.Gemini), storedYouTube, settings.Export, settings.General, settings.Advanced, settings.MarineLifeLocations);
        string directory = Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"config-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(stored, JsonOptions));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
        SettingsSaved?.Invoke();
    }

    internal void SaveYouTube(YouTubeConnectionSettings youtube)
    {
        youtube.Validate(requireClient: false, requireSignIn: false);
        var current = File.Exists(FilePath) ? Load() : new LlmConnectionSettings();
        Save(current with { YouTube = youtube });
    }

    internal void SaveExportDefaults(ExportDefaultSettings export)
    {
        export.Validate();
        Save(Load() with { Export = export });
    }

    internal void SaveGeneral(GeneralSettings general, AdvancedSettings keyframeOptions)
    {
        general.Validate();
        Save(Load() with { General = general, Advanced = keyframeOptions });
    }

    internal string[] ChangeMarineLifeLocation(string location, bool add)
    {
        location = location.Trim();
        if (location.Length == 0)
            throw new ArgumentException(add ? "Type a location to add." : "Select a saved location to delete.");
        var latest = Load();
        var locations = new SortedSet<string>(latest.MarineLifeLocations, StringComparer.OrdinalIgnoreCase);
        if (!(add ? locations.Add(location) : locations.Remove(location)))
            throw new ArgumentException(add ? "This location is already saved." : "Select a saved location to delete.");
        string[] updated = [.. locations];
        Save(latest with { MarineLifeLocations = updated });
        return updated;
    }

    internal void RemoveCredentials(LlmProvider provider)
    {
        var saved = Load();
        var cleared = saved.Profile(provider).WithoutCredentials();
        if (cleared != saved.Profile(provider))
            Save(saved.WithProfile(provider, cleared));
    }

    private static string Protect(string key)
    {
        if (key.Length == 0)
            return "";
        byte[] bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static string Unprotect(string key)
    {
        if (key == "")
            return "";
        byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(key), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
