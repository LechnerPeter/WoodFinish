namespace WoodFinish.Model;

/// <summary>
/// Settings of this installation. Saved as settings.json in %APPDATA%\WoodFinish, outside any repo.
/// The Claude API key is never stored here in plain text: see SettingsStore.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Folder for projects, inventory and the material library. Empty means Documents\WoodFinish.</summary>
    public string DataDir { get; set; } = "";

    /// <summary>Local clone of the Hugo website repo.</summary>
    public string WebsiteRepoPath { get; set; } = "";

    /// <summary>Content section the project pages go into ("content/&lt;section&gt;/").</summary>
    public string WebsiteSection { get; set; } = "woodworking";

    /// <summary>Claude model id used for planning and for writing the web page.</summary>
    public string ClaudeModel { get; set; } = "claude-opus-5-5";

    /// <summary>"low", "medium", "high", "xhigh" or "max".</summary>
    public string ClaudeEffort { get; set; } = "medium";

    /// <summary>Send downscaled copies of the project photos to Claude so it can describe them on the web page.</summary>
    public bool SendPhotosToClaude { get; set; } = true;

    /// <summary>Longest side in pixels of images exported to the website.</summary>
    public int WebImageMaxSize { get; set; } = 1600;

    /// <summary>JPEG quality 1..100 of images exported to the website.</summary>
    public int WebImageJpegQuality { get; set; } = 85;

    /// <summary>Full path of FreeCADCmd.exe for STEP import. Empty means auto-detect.</summary>
    public string FreeCadPath { get; set; } = "";

    /// <summary>Project folder that was open last, reopened on start.</summary>
    public string LastProjectDir { get; set; } = "";

    /// <summary>The API key encrypted with Windows DPAPI for the current user, base64. Empty when none is stored.</summary>
    public string EncryptedApiKey { get; set; } = "";
}
