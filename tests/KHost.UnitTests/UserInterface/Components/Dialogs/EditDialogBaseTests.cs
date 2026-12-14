using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Services;
using KHost.Abstractions.Models;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The close and Save every edit dialog takes from its base: Save answers once and never
/// closes, since closing reports a cancel to the caller.</summary>
public class EditDialogBaseTests : BunitContext
{
    private int _closes;
    private readonly IFlashService _flash = Substitute.For<IFlashService>();

    public EditDialogBaseTests()
    {
        Services.AddSingleton(_flash);
    }

    [Fact]
    public async Task CloseAsync_ClosesAndReportsTheCloseOnce()
    {
        var cut = RenderProbe(name: "Ada");

        await cut.InvokeAsync(cut.Instance.CloseAsync);

        Assert.False(cut.Instance.IsOpen);
        Assert.Equal(1, _closes);
    }

    [Fact]
    public async Task Submit_AValidForm_SavesOnceWithoutClosing()
    {
        var cut = RenderProbe(name: "Ada");

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        Assert.Equal(1, cut.Instance.Saves);
        Assert.Equal(0, cut.Instance.Invalids);
        Assert.True(cut.Instance.IsOpen);
        Assert.Equal(0, _closes);
    }

    [Fact]
    public async Task Submit_AnInvalidForm_SavesNothingAndSaysSo()
    {
        var cut = RenderProbe(name: "");

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        Assert.Equal(0, cut.Instance.Saves);
        Assert.Equal(1, cut.Instance.Invalids);
        Assert.Equal(0, _closes);
    }

    /// <summary>A double click on Save: the second lands while the first is still saving.</summary>
    [Fact]
    public async Task Submit_PressedAgainWhileSaving_SavesOnce()
    {
        var cut = RenderProbe(name: "Ada");
        var hold = new TaskCompletionSource();
        cut.Instance.Hold = hold.Task;

        var first = cut.InvokeAsync(cut.Instance.PressSaveAsync);
        var second = cut.InvokeAsync(cut.Instance.PressSaveAsync);
        hold.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, cut.Instance.Saves);
    }

    /// <summary>Only while one is running: a save that finished (or was refused) can be pressed again.</summary>
    [Fact]
    public async Task Submit_AfterASaveFinished_SavesAgain()
    {
        var cut = RenderProbe(name: "Ada");

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);
        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        Assert.Equal(2, cut.Instance.Saves);
    }

    /// <summary>The store refusing a field (a name already in use) is said under that field, as the
    /// form's own checks are, and the dialog stays open on what was typed.</summary>
    [Fact]
    public async Task ARefusalNamingAField_IsSaidUnderIt_AndTheDialogStaysOpen()
    {
        var cut = RenderProbe(name: "Ada");
        cut.Instance.Refuse = Taken("Name");

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        Assert.Equal(["There is already a singer called “Ada”."], cut.Instance.MessagesFor("Name"));
        Assert.Equal(1, cut.Instance.Invalids);
        Assert.True(cut.Instance.IsOpen);
        Assert.Equal(0, _closes);
        _flash.DidNotReceiveWithAnyArgs().Show(default!, default);
    }

    /// <summary>Until the name changes, Save stays refused without asking the store again.</summary>
    [Fact]
    public async Task ARefusedField_SaveAgainUnchanged_DoesNotSave_ChangingItDoes()
    {
        var cut = RenderProbe(name: "Ada");
        cut.Instance.Refuse = Taken("Name");
        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);
        Assert.Equal(1, cut.Instance.Saves);

        cut.Instance.Refuse = null;
        await cut.InvokeAsync(() => cut.Instance.Rename("Adah"));
        Assert.Empty(cut.Instance.MessagesFor("Name"));
        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        Assert.Equal(2, cut.Instance.Saves);
    }

    [Fact]
    public async Task ARefusalNamingNoField_IsAWarning_AndTheDialogStaysOpen()
    {
        var cut = RenderProbe(name: "Ada");
        cut.Instance.Refuse = new KHostException("The file went away.", "Check the drive.", "KH-TEST");

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        _flash.Received(1).Show("The file went away.", FlashType.Warning);
        Assert.True(cut.Instance.IsOpen);
        Assert.Empty(cut.Instance.MessagesFor("Name"));
    }

    /// <summary>A field this form does not have can't be pointed at: said as a warning instead.</summary>
    [Fact]
    public async Task ARefusalNamingAFieldTheFormHasNot_IsAWarning()
    {
        var cut = RenderProbe(name: "Ada");
        cut.Instance.Refuse = Taken("FilePath");

        await cut.InvokeAsync(cut.Instance.PressSaveAsync);

        _flash.Received(1).Show("There is already a singer called “Ada”.", FlashType.Warning);
    }

    private static KHostException Taken(string field)
        => new("There is already a singer called “Ada”.", "Pick another.", "KH-USER-NAME-TAKEN") { Field = field };

    private IRenderedComponent<Probe> RenderProbe(string name)
        => Render<Probe>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Name, name)
            .Add(p => p.OnClose, () => _closes++));

    /// <summary>An edit dialog with one field that must not be blank, and nothing drawn.</summary>
    public sealed class Probe : EditDialogBase
    {
        private readonly NameModel _model = new();

        [Parameter] public string Name { get; set; } = "";

        public int Saves { get; private set; }
        public int Invalids { get; private set; }

        /// <summary>What a save waits on before it finishes; none finishes at once.</summary>
        public Task? Hold { get; set; }

        public Task PressSaveAsync() => SubmitAsync();

        protected override void OnInitialized()
        {
            _model.Name = Name;
            EditContext = new EditContext(_model);

            var messages = new ValidationMessageStore(EditContext);
            EditContext.OnValidationRequested += (_, _) =>
            {
                messages.Clear();
                if (string.IsNullOrWhiteSpace(_model.Name))
                    messages.Add(EditContext.Field(nameof(NameModel.Name)), "A name is needed.");
            };
        }

        /// <summary>What the store says to the next save, if anything.</summary>
        public KHostException? Refuse { get; set; }

        public IEnumerable<string> MessagesFor(string field) => EditContext.GetValidationMessages(EditContext.Field(field));

        public void Rename(string name)
        {
            _model.Name = name;
            EditContext.NotifyFieldChanged(EditContext.Field(nameof(NameModel.Name)));
        }

        protected override Task SaveAsync()
        {
            Saves++;
            if (Refuse is { } refused) throw refused;
            return Hold ?? Task.CompletedTask;
        }

        protected override void OnInvalidSubmit() => Invalids++;

        private sealed class NameModel
        {
            public string Name { get; set; } = "";
        }
    }
}
