using Bunit;
using KHost.Abstractions.Exceptions;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The layout's boundary (no OnFailed, as MainLayout and SetupLayout use it) around a page
/// that throws as it opens: it must explain once and stop, not reopen the page for ever.</summary>
public class KHostErrorBoundaryRepeatTests : BunitContext
{
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly FakeTimeProvider _clock = new();

    public KHostErrorBoundaryRepeatTests()
    {
        Services.AddSingleton(_dialogs);
        Services.AddSingleton<TimeProvider>(_clock);
        AlwaysThrows.Opened = 0;
        AlwaysThrowsAsync.Opened = 0;
        ThrowsOnce.Opened = 0;
    }

    [Fact]
    public void APageThatThrowsAsItOpens_IsExplainedOnce_ThenLeftAsTheErrorContent()
    {
        var cut = Render<KHostErrorBoundary>(p => p.AddChildContent<AlwaysThrows>());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".blazor-error-boundary")));
        Thread.Sleep(200);

        Assert.Equal(1, ErrorsShown());
        Assert.Equal(2, AlwaysThrows.Opened);
    }

    [Fact]
    public void APageWhoseAsyncReadFailsEveryTime_IsExplainedOnce_ThenLeftAsTheErrorContent()
    {
        var cut = Render<KHostErrorBoundary>(p => p.AddChildContent<AlwaysThrowsAsync>());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".blazor-error-boundary")));
        Thread.Sleep(200);

        Assert.Equal(1, ErrorsShown());
        Assert.Equal(2, AlwaysThrowsAsync.Opened);
    }

    [Fact]
    public void APageThatThrowsOnlyOnce_IsShownAgain()
    {
        var cut = Render<KHostErrorBoundary>(p => p.AddChildContent<ThrowsOnce>());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".page")));

        Assert.Equal(1, ErrorsShown());
        Assert.Empty(cut.FindAll(".blazor-error-boundary"));
    }

    /// <summary>A failure well after the page came back is a new one: explained, and the page drawn again.</summary>
    [Fact]
    public async Task AFailureLongAfterTheLastRecovery_IsExplained_AndThePageDrawnAgain()
    {
        var cut = Render<KHostErrorBoundary>(p => p.AddChildContent<ThrowsOnClick>());
        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button")));

        _clock.Advance(TimeSpan.FromMinutes(1));
        await cut.InvokeAsync(() => cut.Find("button").Click());

        cut.WaitForAssertion(() => Assert.Equal(2, ErrorsShown()));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button")));
        Assert.Empty(cut.FindAll(".blazor-error-boundary"));
    }

    /// <summary>Leaving the page that failed lets the next one draw: the host is not stuck on the error.</summary>
    [Fact]
    public void GoingToAnotherPage_AfterGivingUp_DrawsItAgain()
    {
        var cut = Render<KHostErrorBoundary>(p => p.AddChildContent<AlwaysThrows>());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".blazor-error-boundary")));

        cut.Render(p => p.AddChildContent("<p class=\"page\">Settings</p>"));
        Services.GetRequiredService<NavigationManager>().NavigateTo("/settings");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".page")));
    }

    private int ErrorsShown()
        => _dialogs.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDialogService.ShowErrorAsync));

    public sealed class AlwaysThrows : ComponentBase
    {
        public static int Opened;

        protected override void OnInitialized()
        {
            Interlocked.Increment(ref Opened);
            throw new KHostException("The settings could not be read.", "Check the database.", "KH-TEST");
        }
    }

    public sealed class AlwaysThrowsAsync : ComponentBase
    {
        public static int Opened;

        protected override async Task OnInitializedAsync()
        {
            Interlocked.Increment(ref Opened);
            await Task.Delay(1);
            throw new InvalidOperationException("database is locked");
        }
    }

    public sealed class ThrowsOnce : ComponentBase
    {
        public static int Opened;

        protected override void OnInitialized()
        {
            if (Interlocked.Increment(ref Opened) == 1)
                throw new InvalidOperationException("first read failed");
        }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "p");
            builder.AddAttribute(1, "class", "page");
            builder.CloseElement();
        }
    }

    public sealed class ThrowsOnClick : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "onclick", EventCallback.Factory.Create(this, Fail));
            builder.CloseElement();
        }

        private static void Fail() => throw new InvalidOperationException("a click went wrong");
    }
}
