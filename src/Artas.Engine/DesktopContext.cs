using System.Text.Json;
using Artas.Core.Workspace;
using Artas.Execution.Contracts;
using Artas.Execution.ProjectChat;
using Artas.Integrations.Contracts;
using Artas.Presentation.ViewModels;

namespace Artas.Engine;

internal sealed class DesktopContext(DesktopChannel channel)
{
    internal Action Invalidate { get; set; } = () => { };
    internal Artas.Execution.Tools.PresentationSources? Sources { get; init; }
    internal DesktopPreparation? Preparation { get; init; }
    internal DesktopModels? Models { get; set; }
    internal string? ChatDirectory { get; set; }
    internal Artas.AI.Contracts.IReasoningProvider? ManualApi { get; set; }
    internal Artas.AI.Contracts.IReasoningProvider? ApiProbe { get; set; }
    internal Artas.Core.Privacy.PrivacyGateway? ExplicitGateway { get; set; }
    internal Artas.AI.Contracts.IReasoningProvider? ChatProvider { get; set; }
    internal Artas.Core.Privacy.PrivacyGateway? Gateway { get; set; }
    internal IWorkspaceService? Workspace { get; set; }
    internal ITerminalSessionService? TerminalSessions { get; set; }
    internal IProjectChatService? ProjectChat { get; set; }
    internal IMcpServerManager? McpServers { get; set; }
    internal ILocalModelManager? LocalModels { get; set; }
    internal Artas.AI.Providers.ApiProviderCatalog? ApiProviders { get; set; }
    internal Artas.Core.Audio.IVoiceCenter? VoiceCenter { get; set; }
    internal Artas.AI.Usage.ProviderUsageTracker? ProviderUsageTracker { get; set; }
    internal System.Text.Json.Nodes.JsonObject? ProviderSettings { get; set; }
    internal Artas.Core.Skills.IArtasSkillLibrary? Skills { get; set; }
    internal Artas.Execution.Applications.ApplicationCatalog? Applications { get; set; }
    internal Artas.Core.Tools.IDesktopLauncher? DesktopLauncher { get; set; }

    internal async Task<IReadOnlyList<string>> PickAsync(string title, bool folder=false, bool multiple=false, string filter="")
    {
        var value = await channel.RequestAsync("pick", new { title, folder, multiple, filter }, CancellationToken.None);
        return value.Deserialize<string[]>() ?? [];
    }

    internal DesktopBridge Connect(MainWindowViewModel vm)
    {
        var bridge = new DesktopBridge(this, vm, new DesktopProject(Workspace!), TerminalSessions!, ProjectChat!, McpServers!, VoiceCenter, LocalModels, ApiProviders);
        vm.OperatorFolders = bridge.OperatorFolders;
        vm.PickOutputFolder = bridge.PickOutputFolderAsync;
        vm.ChatScope = () => bridge.ChatScope;
        vm.ChatFiles = bridge.CurrentFiles;
        vm.ImageUrls = bridge.CurrentImages;
        return bridge;
    }
}
