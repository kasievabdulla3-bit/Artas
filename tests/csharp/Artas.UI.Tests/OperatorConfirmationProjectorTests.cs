using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Presentation.ViewModels;
using Xunit;

namespace Artas.UI.Tests;

public sealed class OperatorConfirmationProjectorTests
{
    [Fact]
    public void DestructiveDeleteConfirmationExposesExactTargetCountsAndIrreversibility()
    {
        var definition = new ToolDefinition("delete_path", "delete", ToolRiskLevel.Destructive, false, true, false);
        var facts = new ToolConfirmationFacts("/project/tree", ["/project/tree"], 7, 128, true, true, "Необратимое удаление точной цели.", "Отмена не удаляет цель.");
        const string exact = "Удаление необратимо. Элементов: 7; байт: 128.\n/project/tree";

        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("delete_path", definition, facts, "/project/tree", exact, OperatorConfirmationOrigin.DirectCommand);

        Assert.Equal(OperatorConfirmationKind.ToolAction, snapshot.Kind);
        Assert.Equal(OperatorConfirmationActionKind.FileDelete, snapshot.ActionKind);
        Assert.Equal(OperatorConfirmationRisk.Destructive, snapshot.Risk);
        Assert.Equal("/project/tree", snapshot.TargetSummary);
        Assert.Equal(["/project/tree"], snapshot.TargetPaths);
        Assert.Equal(7, snapshot.AffectedItemCount);
        Assert.Equal(128, snapshot.AffectedByteCount);
        Assert.True(snapshot.Destructive);
        Assert.True(snapshot.Irreversible);
        Assert.True(snapshot.FileMutation);
        Assert.False(snapshot.InputInjection);
        Assert.False(snapshot.ExternalTransmissionPossible);
        Assert.True(snapshot.PartialMutationPossible);
        Assert.False(snapshot.AdditionalExactConfirmationsPossible);
        Assert.False(snapshot.DetailsIncomplete);
        Assert.Equal(exact, snapshot.ExactTextFallback);
    }

    [Fact]
    public void InputInjectionConfirmationHonestlyLeavesIrreversibilityUnknown()
    {
        var definition = new ToolDefinition("type_text", "type", ToolRiskLevel.LocalMutation, false, false, true);
        const string exact = "Автономный план хочет ввести текст в другое окно.";

        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("type_text", definition, null, "0x20: Editor; hello", exact, OperatorConfirmationOrigin.AutonomousStep);

        Assert.Equal(OperatorConfirmationActionKind.InputInjection, snapshot.ActionKind);
        Assert.Equal(OperatorConfirmationOrigin.AutonomousStep, snapshot.Origin);
        Assert.True(snapshot.InputInjection);
        Assert.False(snapshot.FileMutation);
        Assert.False(snapshot.ExternalTransmissionPossible);
        Assert.Null(snapshot.Irreversible);
        Assert.False(snapshot.DetailsIncomplete);
        Assert.Contains("реальные события", snapshot.ConsequenceSummary);
        Assert.Equal(exact, snapshot.ExactTextFallback);
    }

    [Fact]
    public void NetworkConfirmationExposesExternalTransmissionPossibility()
    {
        var definition = new ToolDefinition("fetch_webpage", "fetch", ToolRiskLevel.ExternalEffect, true, false, false);

        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("fetch_webpage", definition, null, "http://127.0.0.1:8080/page", "exact network text", OperatorConfirmationOrigin.DirectCommand);

        Assert.Equal(OperatorConfirmationActionKind.NetworkAccess, snapshot.ActionKind);
        Assert.Equal(OperatorConfirmationRisk.ExternalEffect, snapshot.Risk);
        Assert.True(snapshot.ExternalTransmissionPossible);
        Assert.False(snapshot.FileMutation);
        Assert.Equal("http://127.0.0.1:8080/page", snapshot.TargetSummary);
    }

    [Fact]
    public void OrdinaryConfirmationKeepsExactBackendTextAsMandatoryFallback()
    {
        var definition = new ToolDefinition("set_clipboard", "clipboard", ToolRiskLevel.LocalMutation, false, false, false);
        const string exact = "Existing clipboard content will be replaced irreversibly until another copy operation.";

        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("set_clipboard", definition, null, "clipboard://text", exact, OperatorConfirmationOrigin.DirectCommand);

        Assert.Equal(OperatorConfirmationActionKind.ClipboardReplace, snapshot.ActionKind);
        Assert.Equal(OperatorConfirmationRisk.LocalMutation, snapshot.Risk);
        Assert.False(snapshot.DetailsIncomplete);
        Assert.Equal(exact, snapshot.ExactTextFallback);
        Assert.Contains("буфера обмена", snapshot.ConsequenceSummary);
    }

    [Fact]
    public void MissingMetadataIsExplicitlyIncompleteRatherThanCertain()
    {
        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("unknown_future_tool", null, null, null, "exact fallback", OperatorConfirmationOrigin.Unknown);

        Assert.Equal(OperatorConfirmationActionKind.Unknown, snapshot.ActionKind);
        Assert.Equal(OperatorConfirmationRisk.Unknown, snapshot.Risk);
        Assert.Null(snapshot.Destructive);
        Assert.Null(snapshot.InputInjection);
        Assert.True(snapshot.DetailsIncomplete);
        Assert.Contains("недоступны", snapshot.ConsequenceSummary);
        Assert.Equal("exact fallback", snapshot.ExactTextFallback);
    }

    [Fact]
    public void StructuredTargetsAreRedactedAndSingleLineEvenWhenExactFallbackStaysVerbatim()
    {
        var definition = new ToolDefinition("delete_path", "delete", ToolRiskLevel.Destructive, false, true, false);
        const string hostile = "/project/sk-1111111111aaaaaaaaaaaaaaaa\nsecondary\u0007";
        var facts = new ToolConfirmationFacts(hostile, [hostile], 1, 1, true, true, "secret sk-1111111111aaaaaaaaaaaaaaaa", "cancel");
        const string exact = "exact fallback may remain verbatim: sk-1111111111aaaaaaaaaaaaaaaa";

        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("delete_path", definition, facts, hostile, exact, OperatorConfirmationOrigin.DirectCommand);

        Assert.DoesNotContain("sk-1111111111aaaaaaaaaaaaaaaa", snapshot.TargetSummary);
        Assert.DoesNotContain("sk-1111111111aaaaaaaaaaaaaaaa", snapshot.TargetPaths[0]);
        Assert.DoesNotContain("sk-1111111111aaaaaaaaaaaaaaaa", snapshot.ConsequenceSummary);
        Assert.DoesNotContain('\n', snapshot.TargetSummary!);
        Assert.False(snapshot.TargetSummary!.Any(char.IsControl));
        Assert.Equal(exact, snapshot.ExactTextFallback);
    }

    [Fact]
    public void StructuredInputFactsExposeConsentDisclosedLocalVisualVerification()
    {
        var definition = new ToolDefinition("click_cursor", "click", ToolRiskLevel.Destructive, false, false, true);
        var facts = new ToolConfirmationFacts("500,300", InputInjection: true)
        {
            LocalVisualVerification = true,
        };

        var snapshot = OperatorConfirmationProjector.ForToolConfirmation("click_cursor", definition, facts, "500,300", "exact click text", OperatorConfirmationOrigin.AutonomousStep);
        var card = new OperatorConfirmationCardViewModel(snapshot);

        Assert.True(snapshot.LocalVisualVerification);
        Assert.False(snapshot.ExternalTransmissionPossible);
        Assert.Contains("локальная проверка пикселей без сохранения изображения", card.SafetyFactsText);
    }

    [Fact]
    public void PlanApprovalGroupsConsequencesWithoutBroadeningStepAuthorization()
    {
        var plan = new[]
        {
            new AutonomousStep("создай папку alpha", "create_folder", new Dictionary<string, object?> { ["path"] = "alpha" }),
            new AutonomousStep("удали файл old.txt", "delete_path", new Dictionary<string, object?> { ["path"] = "old.txt" }),
        };
        ToolDefinition? Lookup(string? tool) => tool switch
        {
            "create_folder" => new ToolDefinition("create_folder", "create", ToolRiskLevel.Destructive, false, true, false),
            "delete_path" => new ToolDefinition("delete_path", "delete", ToolRiskLevel.Destructive, false, true, false),
            _ => null,
        };

        var snapshot = OperatorConfirmationProjector.ForPlanApproval("подготовь проект", plan, OperatorConfirmationPlanPurpose.Initial, "/project", Lookup, "exact plan text");

        Assert.Equal(OperatorConfirmationKind.AutonomousPlan, snapshot.Kind);
        Assert.Equal(OperatorConfirmationActionKind.AutonomousPlanExecution, snapshot.ActionKind);
        Assert.Equal(OperatorConfirmationPlanPurpose.Initial, snapshot.PlanPurpose);
        Assert.Equal(2, snapshot.PlanStepCount);
        Assert.True(snapshot.Destructive);
        Assert.True(snapshot.Irreversible);
        Assert.True(snapshot.FileMutation);
        Assert.True(snapshot.AdditionalExactConfirmationsPossible);
        Assert.Equal("/project", snapshot.TrustedRootPath);
        Assert.Empty(snapshot.TargetPaths);
        Assert.Equal("exact plan text", snapshot.ExactTextFallback);
        Assert.Contains("отдельного точного подтверждения", snapshot.ConsequenceSummary);
    }

    [Fact]
    public void PlanApprovalWithUnknownStepKeepsAdditionalConfirmationsUnknown()
    {
        var plan = new[] { new AutonomousStep("сделай неизвестное", "future_tool", new Dictionary<string, object?>()) };

        var snapshot = OperatorConfirmationProjector.ForPlanApproval("цель", plan, OperatorConfirmationPlanPurpose.Initial, null, _ => null, "exact");

        Assert.Null(snapshot.AdditionalExactConfirmationsPossible);
        Assert.True(snapshot.DetailsIncomplete);
        Assert.Equal(OperatorConfirmationRisk.Unknown, snapshot.Risk);
    }

    [Fact]
    public void MemoryAndAuditClearMetadataAreDestructiveAndHonest()
    {
        var memory = OperatorConfirmationProjector.ForMemoryConfirmation(OperatorConfirmationActionKind.MemoryClear, "вся локальная память", 3, false, "memory exact");
        var audit = OperatorConfirmationProjector.ForTaskHistoryClear("audit exact");

        Assert.Equal(3, memory.AffectedItemCount);
        Assert.True(memory.Destructive);
        Assert.True(memory.Irreversible);
        Assert.True(memory.FileMutation);
        Assert.Equal("memory exact", memory.ExactTextFallback);
        Assert.True(audit.DetailsIncomplete);
        Assert.True(audit.Destructive);
        Assert.True(audit.FileMutation);
        Assert.Equal("audit exact", audit.ExactTextFallback);
    }
}
