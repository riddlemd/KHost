using Bunit;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc in an edit dialog closes it only when nothing was changed: a stray key must not
/// throw away an edit the way the header X does on purpose.</summary>
public class EditDialogEscapeTests : BunitContext
{
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();

    public EditDialogEscapeTests() => Services.AddSingleton(_dialogs);

    [Fact]
    public async Task Escape_NothingChanged_Closes()
    {
        var closed = false;
        var cut = Render<EscapingEditDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed = true));

        await cut.InvokeAsync(cut.Instance.PressEscapeAsync);

        Assert.True(closed);
        await _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
    }

    [Fact]
    public async Task Escape_WithAChange_AsksInsteadOfClosing()
    {
        var closed = false;
        var cut = Render<EscapingEditDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed = true));
        cut.Instance.Change();

        await cut.InvokeAsync(cut.Instance.PressEscapeAsync);

        Assert.False(closed);
        await _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
    }

    [Fact]
    public async Task Escape_WithAChange_DiscardCloses()
    {
        var closed = false;
        Func<Task>? discard = null;
        _dialogs.ShowUnsavedChangesAsync(Arg.Any<Func<Task>>(), Arg.Do<Func<Task>>(d => discard = d), Arg.Any<string?>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);
        var cut = Render<EscapingEditDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed = true));
        cut.Instance.Change();
        await cut.InvokeAsync(cut.Instance.PressEscapeAsync);

        await cut.InvokeAsync(discard!);

        Assert.True(closed);
    }

    /// <summary>A control that writes the model without telling the form (a colour picker, a preset
    /// button, a plain checkbox) still counts: what Save would store is compared with what opened.</summary>
    [Fact]
    public async Task Escape_AfterAChangeTheFormNeverHeard_Asks()
    {
        var closed = false;
        var cut = Render<EscapingEditDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed = true));
        cut.Instance.Write("Ada");

        await cut.InvokeAsync(cut.Instance.PressEscapeAsync);

        Assert.False(closed);
        await _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
    }

    [Fact]
    public async Task Escape_AfterAChangeIsPutBack_Closes()
    {
        var closed = false;
        var cut = Render<EscapingEditDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed = true));
        cut.Instance.Write("Ada");
        cut.Instance.Write("");

        await cut.InvokeAsync(cut.Instance.PressEscapeAsync);

        Assert.True(closed);
        await _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
    }

    public sealed class EscapingEditDialog : EditDialogBase
    {
        private readonly Model _model = new();

        protected override void OnInitialized() => EditContext = new EditContext(_model);

        public Task PressEscapeAsync() => EscapeAsync();

        public void Change() => EditContext.NotifyFieldChanged(EditContext.Field(nameof(Model.Name)));

        /// <summary>Straight onto the model, as a control outside the form does.</summary>
        public void Write(string name) => _model.Name = name;

        protected override Task SaveAsync() => Task.CompletedTask;

        private sealed class Model
        {
            public string Name { get; set; } = "";
        }
    }
}
