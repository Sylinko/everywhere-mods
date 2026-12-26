using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Everywhere.AI;
using Everywhere.Chat;
using Everywhere.Harness;
using Everywhere.I18N;
using Everywhere.Modding;
using Everywhere.Modding.Abstractions;
using Everywhere.Modding.Testing;
using Everywhere.Patches.Contracts.Views;
using Everywhere.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using MEAI = Microsoft.Extensions.AI;

namespace Everywhere.Mods.InputPrediction.Tests;

[NonParallelizable]
public sealed class InputPredictionModTests
{
    private const string ModId = "everywhere.input-prediction";
    private const string Prediction = "那切换会话的时候呢？";
    private static readonly string PredictionResponse = JsonSerializer.Serialize(new { prediction = Prediction });

    [Test]
    public async Task CompletedTurn_WhenRequestingPrediction_DescribesTheJsonContractInTheUserPrompt()
    {
        var client = await RunWithChatAsync(
            _ => Task.FromResult(PredictionResponse),
            (host, _, _, chat) => GenerateTurnAsync(host, chat));

        // The provider only needs to support ordinary text completion, not a response schema.
        client.Received(1).GetStreamingResponseAsync(
            Arg.Is<IEnumerable<MEAI.ChatMessage>>(messages => HasPredictionContract(messages.Last())),
            Arg.Is<MEAI.ChatOptions>(options => options.ToolMode is MEAI.NoneChatToolMode && options.ResponseFormat == null),
            Arg.Any<CancellationToken>());
    }

    private static bool HasPredictionContract(MEAI.ChatMessage message)
    {
        return message.Role == MEAI.ChatRole.User &&
            message.Text.Contains("\"prediction\"", StringComparison.Ordinal) &&
            message.Text.Contains("null", StringComparison.Ordinal);
    }

    private static IEnumerable<string> RejectedResponses()
    {
        yield return """{"prediction":null}""";
        yield return Prediction;
        yield return """{"prediction":"unfinished""";
        yield return $"```json\n{PredictionResponse}\n```";
        yield return """{"prediction":false}""";
        yield return """{"Prediction":"wrong case"}""";
        yield return """{"prediction":"first","prediction":"second"}""";
        yield return """{"prediction":"next","reason":"extra field"}""";
        yield return """{"prediction":"   "}""";
        yield return """{"prediction":"first\nsecond"}""";
        yield return """{"prediction":"prefix\uFFFCsuffix"}""";
        yield return JsonSerializer.Serialize(new { prediction = new string('a', 121) });
    }

    [TestCaseSource(nameof(RejectedResponses))]
    public async Task CompletedTurn_WhenPredictionIsNullOrInvalid_SkipsPreviewWithoutRetrying(string response)
    {
        var requests = 0;
        await RunWithChatAsync(
            _ =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult(response);
            },
            async (host, _, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                Assert.That(requests, Is.EqualTo(1));
                Assert.That(HasAcceptHint(editor), Is.False);
                Assert.That(chat.Input.HasContent, Is.False);
            });
    }

    [Test]
    public async Task CompletedTurn_WhenTabIsPressed_InsertsOnlyTheSuggestionWithoutSending()
    {
        await RunWithChatAsync(
            _ => Task.FromResult("""{"prediction":"那 \"切换会话\" 呢\uFF1F"}"""),
            async (host, window, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                var previousLocale = LocaleManager.CurrentLocale;
                try
                {
                    LocaleManager.CurrentLocale = LocaleName.ZhHans;
                    await host.DrainUIAsync();
                    window.UpdateLayout();
                    Assert.That(chat.Input.HasContent, Is.False);
                    Assert.That(editor.IsComposing, Is.False);
                    Assert.That(HasHint(editor, "按 Tab 接受"), Is.True);

                    LocaleManager.CurrentLocale = LocaleName.En;
                    Assert.That(HasHint(editor, "Press Tab to accept"), Is.True);

                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                    await host.DrainUIAsync();

                    Assert.That(chat.Input.ActiveDraft.Text, Is.EqualTo("那 \"切换会话\" 呢？"));
                    Assert.That(chat.Data.SelectedTurns, Has.Count.EqualTo(1));
                    Assert.That(chat.Data.SelectedNodes, Has.Count.EqualTo(3));
                    Assert.That(HasHint(editor, "Press Tab to accept"), Is.False);
                }
                finally
                {
                    LocaleManager.CurrentLocale = previousLocale;
                }
            });
    }

    [Test]
    public async Task VisibleSuggestion_WhenFontSizeChanges_CentersTheBadgeAndKeepsHeightOnTab()
    {
        await RunWithChatAsync(
            _ => Task.FromResult(PredictionResponse),
            async (host, window, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                var input = editor.FindAncestorOfType<ChatInputArea>()
                    ?? throw new AssertionException("The main composer is missing.");
                var innerEditor = editor.GetTemplateDescendants().OfType<TextEditor>().Single();
                var view = innerEditor.TextArea.TextView;

                // Exercise the same live preview at both ends of the application's font scale.
                foreach (var (fontSize, theme) in new[] { (18d, ThemeVariant.Dark), (12d, ThemeVariant.Light) })
                {
                    window.RequestedThemeVariant = theme;
                    window.Resources["FontSizeM"] = fontSize;
                    window.Resources["FontSizeS"] = fontSize * 0.914;
                    window.Resources["LineHeightM"] = fontSize * 1.5;
                    window.UpdateLayout();

                    var line = view.VisualLines.Single();
                    var runs = line.TextLines.Single().TextRuns;
                    var textRuns = runs.OfType<ShapedTextRun>().ToArray();
                    Assert.That(string.Concat(textRuns.Select(run => run.Text.ToString())), Is.EqualTo(Prediction));

                    var text = textRuns.First();
                    var foreground = text.Properties.ForegroundBrush as ISolidColorBrush;
                    Assert.That(text.Properties.FontRenderingEmSize, Is.EqualTo(fontSize));
                    Assert.That(foreground?.Color, Is.EqualTo(editor.FindResource(theme, "MutedColor")));

                    var badge = runs.OfType<CenteredInlineObjectRun>().Single().Element;
                    var center = badge.TranslatePoint(new Point(0, badge.Bounds.Height / 2), view)
                        ?? throw new AssertionException("The acceptance hint is not attached.");
                    var baseline = line.GetVisualPosition(0, VisualYPosition.Baseline);
                    var textCenter = baseline.Y - text.Baseline + text.Size.Height / 2;
                    var label = badge.GetVisualDescendants().OfType<TextBlock>().Single();
                    using (Assert.EnterMultipleScope())
                    {
                        Assert.That(HasAcceptHint(editor), Is.True);
                        Assert.That(label.FontSize, Is.EqualTo(editor.FindResource(theme, "FontSizeS")));
                        Assert.That(center.Y, Is.EqualTo(textCenter).Within(0.5));
                    }
                }

                var height = input.Bounds.Height;
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                await host.DrainUIAsync();
                window.UpdateLayout();

                Assert.That(chat.Input.ActiveDraft.Text, Is.EqualTo(Prediction));
                Assert.That(input.Bounds.Height, Is.EqualTo(height));
            });
    }

    [Test]
    public async Task PendingPrediction_WhenTypingThenClearing_CancelsAndNeverRestoresTheSuggestion()
    {
        await RunWithPendingPredictionAsync((_, window, _, chat) =>
        {
            window.KeyTextInput("x");
            Assert.That(chat.Input.ActiveDraft.Text, Is.EqualTo("x"));
            chat.Input.ActiveDraft.Text = null;
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task PendingPrediction_WhenPasting_CancelsBeforeClipboardDataArrives()
    {
        await RunWithPendingPredictionAsync((_, _, editor, _) =>
        {
            editor.RaiseEvent(new RoutedEventArgs(TextBox.PastingFromClipboardEvent) { Handled = true });
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task PendingPrediction_WhenDictationStarts_CancelsWithoutDisplacingTheVoiceSession()
    {
        await RunWithPendingPredictionAsync((_, _, editor, _) =>
        {
            using var voice = editor.BeginComposition();
            Assert.That(editor.IsComposing, Is.True);
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task PendingPrediction_WhenNativePreeditStartsWithNull_CancelsBeforeMarkedText()
    {
        await RunWithPendingPredictionAsync((_, _, editor, _) =>
        {
            var innerEditor = editor.GetTemplateDescendants().OfType<TextEditor>().Single();
            var preedit = PreeditChangedEventRegistry.PreeditChangedEvent;
            innerEditor.TextArea.RaiseEvent(new PreeditChangedEventArgs(preedit, null, default));
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task PendingPrediction_WhenSwitchingChats_ContinuesAndReturnsOnlyToItsOriginalDraft()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        await RunWithChatAsync(
            token =>
            {
                Interlocked.Increment(ref requests);
                started.TrySetResult();
                return reply.Task.WaitAsync(token);
            },
            async (host, window, editor, chat) =>
            {
                var turn = GenerateTurnAsync(host, chat);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var manager = host.Services.GetRequiredService<IChatContextManager>();
                var next = manager.CreateChat(isTemporary: true);
                await host.DrainUIAsync();
                next.Input.ActiveDraft.Text = "另一段草稿";
                reply.SetResult(PredictionResponse);
                await turn;

                Assert.That(HasAcceptHint(editor), Is.False);
                Assert.That(next.Input.ActiveDraft.Text, Is.EqualTo("另一段草稿"));
                await SwitchToAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                Assert.That(chat.Input.HasContent, Is.False);

                manager.CreateChat(isTemporary: true);
                await host.DrainUIAsync();
                Assert.That(HasAcceptHint(editor), Is.False);
                await SwitchToAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                Assert.That(requests, Is.EqualTo(1));

                editor.Focus();
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                await host.DrainUIAsync();
                Assert.That(chat.Input.ActiveDraft.Text, Is.EqualTo(Prediction));
                chat.Input.ActiveDraft.Text = null;
                manager.CreateChat(isTemporary: true);
                await SwitchToAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.False);
            });
    }

    [Test]
    public async Task BackgroundTurn_WhenAnotherChatIsSelected_PredictsWithoutReplacingTheVisibleSuggestion()
    {
        var backgroundStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backgroundReply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        await RunWithChatAsync(
            token =>
            {
                if (Interlocked.Increment(ref requests) == 1)
                {
                    backgroundStarted.SetResult();
                    return backgroundReply.Task.WaitAsync(token);
                }

                return Task.FromResult("""{"prediction":"当前对话"}""");
            },
            async (host, window, editor, chat) =>
            {
                var manager = host.Services.GetRequiredService<IChatContextManager>();
                var next = manager.CreateChat(isTemporary: true);
                var background = GenerateTurnAsync(host, chat);
                await backgroundStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

                // Let the current chat overtake the background request. Both must keep their own result.
                await GenerateTurnAsync(host, next);
                Assert.That(HasAcceptHint(editor), Is.True);
                backgroundReply.SetResult(PredictionResponse);
                await background;
                Assert.That(requests, Is.EqualTo(2));

                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                await host.DrainUIAsync();
                Assert.That(next.Input.ActiveDraft.Text, Is.EqualTo("当前对话"));
                await SwitchToAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                editor.Focus();
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                await host.DrainUIAsync();
                Assert.That(chat.Input.ActiveDraft.Text, Is.EqualTo(Prediction));
            });
    }

    [Test]
    public async Task VisibleSuggestion_WhenBranchChanges_ReturnsOnlyWithItsAssistantNode()
    {
        await RunWithChatAsync(
            _ => Task.FromResult(PredictionResponse),
            async (host, _, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                var assistant = chat.Data.SelectedNodes[^1];
                var user = chat.Data.SelectedNodes[^2];
                await chat.DispatchAsync(() => chat.Data.CreateBranchOn(assistant, new AssistantChatMessage()));
                await host.DrainUIAsync();
                Assert.That(HasAcceptHint(editor), Is.False);
                await chat.DispatchAsync(() => chat.Data.SelectChild(user, assistant));
                await host.DrainUIAsync();
                Assert.That(HasAcceptHint(editor), Is.True);
            });
    }

    [Test]
    public async Task PendingPrediction_WhenModIsDisabled_CancelsBeforeUnloading()
    {
        await RunWithPendingPredictionAsync(async (host, _, _, _) =>
        {
            var result = await host.ModManager.SetEnabledAsync(ModId, isEnabled: false);
            Assert.That(result.Status, Is.EqualTo(ModOperationStatus.Applied));
        });
    }

    private static async Task RunWithPendingPredictionAsync(
        Func<ModTestHost, ChatWindow, ChatTextEditor, RootChatContext, Task> interrupt)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await RunWithChatAsync(
            async token =>
            {
                started.SetResult();
                using var registration = token.Register(() => canceled.TrySetResult());
                await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return PredictionResponse;
            },
            async (host, window, editor, chat) =>
            {
                var turn = GenerateTurnAsync(host, chat);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await interrupt(host, window, editor, chat);
                await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await turn;

                var current = host.Services.GetRequiredService<IChatContextManager>().Current;
                Assert.That(current.Input.HasContent, Is.False);
                Assert.That(HasAcceptHint(editor), Is.False);
            });
    }

    [Test]
    public async Task VisibleSuggestion_WhenEscapeIsPressed_DismissesWithoutEditingTheDraft()
    {
        await RunWithChatAsync(
            _ => Task.FromResult(PredictionResponse),
            async (host, window, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                await host.DrainUIAsync();

                Assert.That(HasAcceptHint(editor), Is.False);
                Assert.That(chat.Input.HasContent, Is.False);

                host.Services.GetRequiredService<IChatContextManager>().CreateChat(isTemporary: true);
                await SwitchToAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.False);
            });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task VisibleSuggestion_WhenTemplateIsReapplied_RestoresTheSuggestionInTheCurrentEditor(bool shouldReplaceEditor)
    {
        await RunWithChatAsync(
            _ => Task.FromResult(PredictionResponse),
            async (host, window, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                var input = editor.FindAncestorOfType<ChatInputArea>()
                    ?? throw new AssertionException("The main composer is missing.");
                var target = shouldReplaceEditor ? (TemplatedControl)input : editor;
                var template = target.Template;
                target.Template = null;
                target.ApplyTemplate();
                target.Template = template;
                target.ApplyTemplate();
                await host.DrainUIAsync();
                window.UpdateLayout();

                var current = input.TextEditor ?? throw new AssertionException("The main editor is missing.");
                Assert.That(ReferenceEquals(current, editor), Is.EqualTo(!shouldReplaceEditor));
                Assert.That(HasAcceptHint(current), Is.True);

                window.Hide();
                await host.DrainUIAsync();
                window.Show();
                await host.DrainUIAsync();
                Assert.That(HasAcceptHint(current), Is.True);
                current.Focus();
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                await host.DrainUIAsync();
                Assert.That(chat.Input.ActiveDraft.Text, Is.EqualTo(Prediction));
            });
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task VisibleSuggestion_WhenModIsDisabled_UnloadsAndReleasesTheEditor(bool isHidden, bool shouldHover)
    {
        await RunWithChatAsync(
            _ => Task.FromResult(PredictionResponse),
            async (host, window, editor, chat) =>
            {
                await GenerateTurnAsync(host, chat);
                Assert.That(HasAcceptHint(editor), Is.True);
                if (shouldHover)
                {
                    HoverPreviewAndMoveAway(window, editor);
                }

                if (isHidden)
                {
                    window.Hide();
                }

                var result = await host.ModManager.SetEnabledAsync(ModId, isEnabled: false);
                Assert.That(
                    result.Status,
                    Is.EqualTo(ModOperationStatus.Applied),
                    () => string.Join(" | ", host.ModManager.RestartDiagnostics));
                if (isHidden)
                {
                    window.Show();
                    await host.DrainUIAsync();
                }

                Assert.That(HasAcceptHint(editor), Is.False);
                Assert.That(chat.Input.HasContent, Is.False);
                using var dictation = editor.BeginComposition();
                Assert.That(editor.IsComposing, Is.True);
            });
    }

    private static void HoverPreviewAndMoveAway(ChatWindow window, ChatTextEditor editor)
    {
        window.UpdateLayout();
        var view = editor.GetTemplateDescendants().OfType<TextEditor>().Single().TextArea.TextView;
        var preview = view.TranslatePoint(new Point(8, view.Bounds.Height / 2), window)
            ?? throw new AssertionException("The preview is not attached to the window.");
        window.MouseMove(preview);
        Assert.That(view.IsPointerOver, Is.True);
        window.MouseMove(new Point(85, 80));
        Assert.That(view.IsPointerOver, Is.False);
    }

    private static bool HasAcceptHint(ChatTextEditor editor)
    {
        return HasHint(editor, "按 Tab 接受") || HasHint(editor, "Press Tab to accept");
    }

    private static bool HasHint(ChatTextEditor editor, string text)
    {
        return editor.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == text);
    }

    private static async Task SwitchToAsync(ModTestHost host, RootChatContext chat)
    {
        var manager = host.Services.GetRequiredService<IChatContextManager>();
        manager.CurrentMetadata = chat.Data.Metadata;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (manager.CaptureNavigationSnapshot().WasSwitching)
        {
            await Task.Delay(10, timeout.Token);
        }

        await host.DrainUIAsync(timeout.Token);
        Assert.That(manager.Current, Is.SameAs(chat));
    }

    private static async Task GenerateTurnAsync(ModTestHost host, RootChatContext chat)
    {
        var service = host.Services.GetRequiredService<IChatService>();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // The host invokes subscribers in order. Observe completion after the mod, independently
        // of foreground idleness or whether the prediction is currently visible.
        Task ObserveCompletion(ChatTurnCompletion turn, CancellationToken token)
        {
            if (ReferenceEquals(turn.Context, chat))
            {
                completed.TrySetResult();
            }

            return Task.CompletedTask;
        }

        service.TurnCompleted += ObserveCompletion;
        try
        {
            // Enter the real foreground generation after visual acquisition, which requires
            // the desktop automation process and is unrelated to text-only suggestions.
            await chat.ExecuteAsync(async token =>
            {
                var (user, assistant) = await chat.DispatchAsync(() =>
                {
                    var start = chat.Data.StartTurn(new UserChatMessage("输入的时候会发生什么？", []));
                    var response = chat.Data.Append(new AssistantChatMessage { IsBusy = true });
                    return (start, response);
                });
                var result = await service.GenerateAsync(
                    chat,
                    new Assistant(),
                    assistant,
                    CompressionBoundary.Before(user),
                    cancellationToken: token);
                Assert.That(result.Error, Is.Null);
            });
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await host.DrainUIAsync();
        }
        finally
        {
            service.TurnCompleted -= ObserveCompletion;
        }
    }

    private static async Task<MEAI.IChatClient> RunWithChatAsync(
        Func<CancellationToken, Task<string>> predict,
        Func<ModTestHost, ChatWindow, ChatTextEditor, RootChatContext, Task> exercise)
    {
        var factory = Substitute.For<IModelSessionFactory>();
        var client = Substitute.For<MEAI.IChatClient>();
        client.GetStreamingResponseAsync(
                Arg.Any<IEnumerable<MEAI.ChatMessage>>(),
                Arg.Any<MEAI.ChatOptions?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => StreamAsync(
                call.ArgAt<MEAI.ChatOptions?>(1)?.ToolMode is MEAI.NoneChatToolMode,
                predict,
                call.ArgAt<CancellationToken>(2)));
        factory.Create(Arg.Any<Assistant>()).Returns(_ => new TestSession(client));

        await ModTestHost.RunAsync(
            async host =>
            {
                Assert.That(host.Mods.TryGetInfo(ModId, out var info), Is.True);
                Assert.That(info?.State, Is.EqualTo(ModState.Active));
                var chat = host.Services.GetRequiredService<IChatContextManager>().Current;
                var window = host.Services.GetRequiredService<ChatWindow>();
                window.SizeToContent = SizeToContent.Manual;
                window.Width = 580;
                window.Height = 460;
                window.Styles.Add((IStyle)AvaloniaXamlLoader.Load(
                    new Uri("avares://Everywhere.Core/Assets/AvaloniaEditStyles.axaml")));
                window.Show();
                try
                {
                    await host.DrainUIAsync();
                    var input = window.FindControl<ChatInputArea>("ChatInputArea")
                        ?? throw new AssertionException("The main composer is missing.");
                    var editor = input.TextEditor ?? throw new AssertionException("The main editor is missing.");
                    editor.Focus();
                    await exercise(host, window, editor, chat);
                }
                finally
                {
                    window.Hide();
                    await host.DrainUIAsync();
                }
            },
            new ModTestHostOptions
            {
                ConfigureServices = services => services.Replace(ServiceDescriptor.Singleton(factory))
            });

        return client;
    }

    private static async IAsyncEnumerable<MEAI.ChatResponseUpdate> StreamAsync(
        bool isPrediction,
        Func<CancellationToken, Task<string>> predict,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = isPrediction ? await predict(cancellationToken) : "开始输入时，建议会自动消失。";
        yield return new MEAI.ChatResponseUpdate(MEAI.ChatRole.Assistant, text);
    }

    private sealed class TestSession(MEAI.IChatClient client) : ModelSession(
        new AdvancedAssistantConfiguration
        {
            ModelId = "test",
            ContextLimit = 32000,
            InputModalities = Modalities.Text
        },
        new ModelConnection(ModelProviderSchema.OpenAI, "https://test.invalid", null, new HttpClient(), null))
    {
        public override MEAI.IChatClient ChatClient => client;

        public override string Dialect => "openai";
    }
}
