using Artas.Core.Routing;
using Xunit;

namespace Artas.Core.Tests.Routing;

public sealed class AssistantDialogueTests
{
    [Theory]
    [InlineData("Джарвис, можешь создать папку?", "назови её Черновики", "create_folder")]
    [InlineData("Сделай презентацию на 6 слайдов", "про океаны", "compile_research_report")]
    [InlineData("Найди файл", "смета", "search_files")]
    [InlineData("Запусти игру", "Terraria", "launch_app")]
    [InlineData("Создай файл", "план.txt с текстом Успеем?", "create_file")]
    public void DetailCompletesOnlyTheRequestedAction(string request, string answer, string tool)
    {
        var prompt = Assert.IsType<CommandPrompt>(AssistantDialogue.MissingArgument(request));
        var command = AssistantDialogue.Complete(prompt, answer);
        Assert.NotNull(command);
        Assert.Equal(tool, Assert.Single(DeterministicRouter.Match(command)!).Tool);
    }

    [Theory]
    [InlineData("отмена")]
    [InlineData("Сколько времени?")]
    [InlineData("Что ты умеешь")]
    [InlineData("открой первый")]
    [InlineData("создай файл отчет.txt")]
    [InlineData("тест затем удали файл данные.txt")]
    public void NewIntentIsNeverUsedAsAFolderName(string answer)
    {
        var prompt = AssistantDialogue.MissingArgument("создай папку")!;
        Assert.Null(AssistantDialogue.Complete(prompt, answer));
    }
}
