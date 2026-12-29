using System.Text.Json.Nodes;
using Artas.Core.Configuration;
using Artas.Core.Hotkeys;
using Xunit;

namespace Artas.Core.Tests.Configuration;

public sealed class ArtasConfigValidatorTests
{
    private static readonly string[] CtrlAlt = ["ctrl", "alt"];

    [Fact]
    public void DefaultsDoNotAutoDownloadGgufModelsButAllowRuntimeDownload()
    {
        var raw = ArtasConfigValidator.CreateDefaults();

        Assert.True(raw["runtime_auto_download"]!.GetValue<bool>());
    }

    [Fact]
    public void ValidatorResetsUnknownSpeechModelToSafeDefault()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["stt_model"] = "experimental";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("auto", result.Settings["stt_model"]!.GetValue<string>());
        Assert.Contains("stt_model", result.Warnings);
    }

    [Fact]
    public void DefaultsIncludeBoundedCustomApiMonthlyGuards()
    {
        var raw = ArtasConfigValidator.CreateDefaults();

        Assert.Equal(200000L, raw["api_monthly_token_limit"]!.GetValue<long>());
        Assert.Equal(10.0, raw["api_monthly_cost_limit_usd"]!.GetValue<double>());

        raw["api_monthly_token_limit"] = -1;
        raw["api_monthly_cost_limit_usd"] = "bad";
        var result = ArtasConfigValidator.Validate(raw);
        Assert.Equal(0L, result.Settings["api_monthly_token_limit"]!.GetValue<long>());
        Assert.Equal(0.0, result.Settings["api_monthly_cost_limit_usd"]!.GetValue<double>());
        Assert.Contains("api_monthly_token_limit", result.Warnings);
        Assert.Contains("api_monthly_cost_limit_usd", result.Warnings);
    }

    [Fact]
    public void Validate_PreservesUnknownForwardCompatibleKeys()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["future_feature"] = JsonNode.Parse("""{"enabled":true}""");

        var result = ArtasConfigValidator.Validate(raw);

        Assert.True(result.Settings["future_feature"]!["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void Validate_OmitsSecretLikeKeys()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["deepseek_api_key"] = "secret-value";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.False(result.Settings.ContainsKey("deepseek_api_key"));
        Assert.Contains("secret-like configuration key omitted", result.Warnings);
    }

    [Fact]
    public void Validate_InvalidPrivacyBoolFailsClosed()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["privacy_custom_allow_cloud"] = "yes";
        raw["deepseek_enabled"] = 1;

        var result = ArtasConfigValidator.Validate(raw);

        Assert.False(result.Settings["privacy_custom_allow_cloud"]!.GetValue<bool>());
        Assert.False(result.Settings["deepseek_enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void Validate_InvalidPrivacyModeFailsClosed()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["privacy_mode"] = "everything-goes";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("local_only", result.Settings["privacy_mode"]!.GetValue<string>());
    }

    [Fact]
    public void ValidateTrustedRootPath_KeepsBoundedStringAndRejectsWrongType()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["trusted_root_path"] = "/tmp/project";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("/tmp/project", result.Settings["trusted_root_path"]!.GetValue<string>());

        raw = ArtasConfigValidator.CreateDefaults();
        raw["trusted_root_path"] = 42;
        result = ArtasConfigValidator.Validate(raw);

        Assert.Equal(string.Empty, result.Settings["trusted_root_path"]!.GetValue<string>());
        Assert.Contains("trusted_root_path", result.Warnings);
    }

    [Fact]
    public void ValidateCompanionPosition_KeepsCanonicalPairAndRejectsMalformedValues()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["companion_position"] = "2460,1756";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("2460,1756", result.Settings["companion_position"]!.GetValue<string>());

        raw = ArtasConfigValidator.CreateDefaults();
        raw["companion_position"] = "not-a-position";
        result = ArtasConfigValidator.Validate(raw);

        Assert.Equal(string.Empty, result.Settings["companion_position"]!.GetValue<string>());
        Assert.Contains("companion_position", result.Warnings);

        raw = ArtasConfigValidator.CreateDefaults();
        raw["companion_position"] = "-9223372036854775808,0";
        result = ArtasConfigValidator.Validate(raw);

        Assert.Equal(string.Empty, result.Settings["companion_position"]!.GetValue<string>());
        Assert.Contains("companion_position", result.Warnings);
    }

    [Fact]
    public void Validate_ConflictingHotkeysResetBothToDefaults()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["hotkey_toggle_window"] = "ctrl+alt+p";
        raw["hotkey_push_to_talk"] = "ctrl+alt+p";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("ctrl+alt+space", result.Settings["hotkey_toggle_window"]!.GetValue<string>());
        Assert.Equal("ctrl+shift+space", result.Settings["hotkey_push_to_talk"]!.GetValue<string>());
    }

    [Fact]
    public void HotkeySpec_AcceptsAngleBracketModifierSyntax()
    {
        var parsed = HotkeySpec.Parse("<ctrl>+<alt>+a");

        Assert.Equal("a", parsed.Key);
        Assert.True(parsed.Modifiers.SetEquals(CtrlAlt));
    }

    [Fact]
    public void Validate_NullPrivacyModeFailsClosedInsteadOfKeepingHybridDefault()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["privacy_mode"] = null;

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("local_only", result.Settings["privacy_mode"]!.GetValue<string>());
        Assert.Contains("privacy_mode", result.Warnings);
    }

    [Fact]
    public void Validate_PrivacySecretTogglesAreSettingsNotCredentials()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["privacy_custom_block_on_secrets"] = false;
        raw["privacy_custom_redact_secrets"] = false;

        var result = ArtasConfigValidator.Validate(raw);

        Assert.False(result.Settings["privacy_custom_block_on_secrets"]!.GetValue<bool>());
        Assert.False(result.Settings["privacy_custom_redact_secrets"]!.GetValue<bool>());
        Assert.DoesNotContain("secret-like configuration key omitted", result.Warnings);
    }


    [Fact]
    public void Validate_InvalidAppearanceChoicesResetToRaycastDarkDefaults()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["ui_accent"] = "neon-random";
        raw["ui_gray"] = "transparent";
        raw["ui_corner"] = "huge";
        raw["ui_density"] = "microscopic";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("violet", result.Settings["ui_accent"]!.GetValue<string>());
        Assert.Equal("slate", result.Settings["ui_gray"]!.GetValue<string>());
        Assert.Equal("normal", result.Settings["ui_corner"]!.GetValue<string>());
        Assert.Equal("comfortable", result.Settings["ui_density"]!.GetValue<string>());
        Assert.Contains("ui_accent", result.Warnings);
        Assert.Contains("ui_density", result.Warnings);
    }

    [Fact]
    public void Validate_AcceptsExactDensityChoices()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["ui_density"] = "compact";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("compact", result.Settings["ui_density"]!.GetValue<string>());
        Assert.DoesNotContain("ui_density", result.Warnings);
    }

    [Fact]
    public void Validate_CustomAccentNormalizesFlexibleHexAndRejectsMalformedValues()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["ui_custom_accent"] = "12AB7F";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("#12ab7f", result.Settings["ui_custom_accent"]!.GetValue<string>());
        Assert.DoesNotContain("ui_custom_accent", result.Warnings);

        raw = ArtasConfigValidator.CreateDefaults();
        raw["ui_custom_accent"] = "#4fA";
        result = ArtasConfigValidator.Validate(raw);

        Assert.Equal("#44ffaa", result.Settings["ui_custom_accent"]!.GetValue<string>());

        raw = ArtasConfigValidator.CreateDefaults();
        raw["ui_custom_accent"] = "not-a-color";
        result = ArtasConfigValidator.Validate(raw);

        Assert.Equal(string.Empty, result.Settings["ui_custom_accent"]!.GetValue<string>());
        Assert.Contains("ui_custom_accent", result.Warnings);
    }

    [Fact]
    public void HotkeySpec_AcceptsSingleFunctionKey()
    {
        var parsed = HotkeySpec.Parse("F8");

        Assert.Equal(0x77, parsed.VirtualKey);
        Assert.Empty(parsed.Modifiers);
    }

    [Fact]
    public void HotkeySpec_RejectsSingleOrdinaryKey()
    {
        Assert.Throws<FormatException>(() => HotkeySpec.Parse("a"));
    }
}

public sealed class SecretTextRedactorTests
{
    [Fact]
    public void Redact_RedactsStructuredSecretValue()
    {
        var redacted = Artas.Core.Security.SecretTextRedactor.Redact("{\"deepseek_api_key\":\"abc123\",\"other\":\"ok\"}");

        Assert.Contains("[REDACTED_SECRET]", redacted);
        Assert.DoesNotContain("abc123", redacted);
    }
}

public sealed class ProviderNumberValidationTests
{
    [Fact]
    public void Validate_InvalidProviderCostRateDisablesDeepSeek()
    {
        var raw = ArtasConfigValidator.CreateDefaults();
        raw["deepseek_output_cost_per_million"] = "bad";

        var result = ArtasConfigValidator.Validate(raw);

        Assert.False(result.Settings["deepseek_enabled"]!.GetValue<bool>());
        Assert.Contains("deepseek_output_cost_per_million", result.Warnings);
    }
}
