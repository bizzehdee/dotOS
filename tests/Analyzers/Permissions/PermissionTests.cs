using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.PermissionsSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Permissions;

/// <summary>The owner's decisions about apps (#213): what is asked, what is kept and for how long, and what happens when it cannot be read.</summary>
public sealed class PermissionTests
{
    private const string App = "app";
    private const string Ports = "local; TCP 80";
    private const string Key = "permission.app/listen";
    private const AppPermissions Harmless = AppPermissions.Time | AppPermissions.Console | AppPermissions.Gui;

    private readonly PlayedOwner _owner = new();

    [Fact]
    public void WhatIsGivenOnInstallationCanBeSwitchedOff()
    {
        // What is asked for is never among it.
        Assert.Equal(Harmless, Allowed(Harmless | AppPermissions.Network | AppPermissions.Listen));
        Decide(AppPermissions.Console, PermissionState.Refused);
        Assert.True(_owner.WasChanged());
        Assert.Equal(Harmless & ~AppPermissions.Console, Allowed(Harmless));
        Assert.Equal(Harmless, Allowed(Harmless, "other"));
        _owner.Restart();
        Assert.Equal(Harmless & ~AppPermissions.Console, Allowed(Harmless));
        Decide(AppPermissions.Console, PermissionState.Allowed);
        Assert.Equal(Harmless, Allowed(Harmless));
        Assert.Equal(["the owner set console of the app app to refused", "the owner set console of the app app to allowed"], _owner.Audit);
        Assert.Empty(_owner.Questions);
    }

    [Fact]
    public void AYesIsKeptForWhatItWasAbout()
    {
        Assert.Equal(Status.NotFound, Ask(1, question: ""));
        Assert.Equal(Status.WouldBlock, Ask(1));
        Assert.Equal(Status.WouldBlock, Ask(1));                                     // no second question
        _owner.RunThreads();
        Assert.Equal(Status.Ok, Ask(1));
        _owner.Restart();
        Assert.Equal(Status.Ok, Ask(2, question: ""));
        Assert.Equal(["May it?"], _owner.Questions);
        Assert.Equal(Status.NotFound, Ask(2, "local; TCP 80 and TCP 81", ""));
        Assert.Equal(Status.NotFound, Ask(2, "local, internet; TCP 80", ""));
        Assert.Equal(PermissionState.Allowed, State(Ports));
        Assert.Equal(PermissionState.NotDecided, State("local; TCP 81"));
    }

    [Fact]
    public void ANoIsKeptToo()
    {
        _owner.Answer = PromptAnswer.No;
        Ask(1);
        _owner.RunThreads();
        Assert.Equal(Status.MissingRights, Ask(1));
        _owner.Restart();
        Assert.Equal(Status.MissingRights, Ask(2));
        Assert.Single(_owner.Questions);
        // Until the owner wants to be asked again.
        Decide(AppPermissions.Listen, PermissionState.NotDecided);
        Assert.Equal(Status.WouldBlock, Ask(3));
    }

    [Fact]
    public void OnlyThisTimeEndsWithTheRun()
    {
        _owner.Answer = PromptAnswer.OnlyThisTime;
        Ask(1);
        _owner.RunThreads();
        Assert.Equal(Status.Ok, Ask(1));
        Assert.Equal(Status.NotFound, Ask(2, question: ""));                         // another run of the same app
        Assert.Equal("", _owner.Stored.GetValueOrDefault(Key, ""));
        Assert.Equal(Status.Ok, _owner.Asking.EndRun(1));
        Assert.Equal(Status.NotFound, Ask(1, question: ""));
        Assert.Equal(Status.WouldBlock, Ask(1));
        _owner.RunThreads();
        Assert.Equal(Status.Ok, Ask(1));
        // And when the owner takes it back.
        Decide(AppPermissions.Listen, PermissionState.Refused);
        Assert.Equal(Status.MissingRights, Ask(1));
    }

    [Fact]
    public void NoAnswerIsANoForThisRunOnly()
    {
        _owner.Answered = Status.TimedOut;
        Ask(1);
        _owner.RunThreads();
        Assert.Equal(Status.MissingRights, Ask(1));
        Assert.Single(_owner.Questions);
        _owner.Asking.EndRun(1);
        Assert.Equal(Status.WouldBlock, Ask(1));
        // While somebody else's question is there it is asked again.
        _owner.Answered = Status.WouldBlock;
        _owner.RunThreads();
        Assert.Equal(Status.WouldBlock, Ask(1));
    }

    [Fact]
    public void AnAnswerDoesNotUndoWhatTheOwnerDecidedMeanwhile()
    {
        Ask(1);
        _owner.WhileAsked = () => Decide(AppPermissions.Listen, PermissionState.Refused);
        _owner.RunThreads();
        Assert.Equal(Status.MissingRights, Ask(1));
    }

    [Fact]
    public void WhatIsNotUsedForLongHasToBeAskedForAgain()
    {
        Ask(1);
        _owner.RunThreads();
        // Each use counts from its day on. Looking is no use.
        _owner.Today += PermissionService.KeptDays;
        Assert.Equal(Status.Ok, Ask(1));
        _owner.Today += PermissionService.KeptDays;
        Assert.Equal(Status.Ok, Ask(1, question: ""));
        _owner.Today++;
        Assert.Equal(PermissionState.NotDecided, State(Ports));
        Assert.Equal(Status.WouldBlock, Ask(1));
        Assert.Contains("was not used for 90 days", _owner.Audit[^1]);
    }

    [Fact]
    public void WithoutAClockNothingExpires()
    {
        _owner.Today = 0;
        Ask(1);
        _owner.RunThreads();
        Assert.Equal("yes 0: " + Ports, _owner.Stored[Key]);
        // The clock is set later, which is no reason to ask.
        _owner.Today = 20_000;
        Assert.Equal(Status.Ok, Ask(1));
        Assert.Equal("yes 20000: " + Ports, _owner.Stored[Key]);
        _owner.Today = 0;
        Assert.Equal(Status.Ok, Ask(1));
        // One that was ahead does not keep it for ever.
        _owner.Today = 10_000;
        Assert.Equal(Status.Ok, Ask(1));
        Assert.Equal("yes 10000: " + Ports, _owner.Stored[Key]);
        // What is given on installation stays however long.
        _owner.Today = 90_000;
        Assert.Equal(Harmless, Allowed(Harmless));
    }

    [Fact]
    public void AQuestionWaitsForWhatIsOnTheDisk()
    {
        _owner.Stored[Key] = "yes 0: " + Ports;
        _owner.IsLoaded = false;
        _owner.MayWait = true;
        Assert.Equal(Status.WouldBlock, Ask(1));
        _owner.RunThreads();
        Assert.Empty(_owner.Questions);
        _owner.IsLoaded = true;
        Assert.Equal(Status.Ok, Ask(1));
        // But not for ever: there may be no disk.
        _owner.IsLoaded = false;
        _owner.MayWait = false;
        Assert.Equal(Status.WouldBlock, Ask(1, "internet; TCP 9"));
        _owner.RunThreads();
        Assert.Single(_owner.Questions);
    }

    [Fact]
    public void AConfigThatForgotDoesNotAllow()
    {
        Decide(AppPermissions.Console, PermissionState.Refused);
        _owner.RestartConfig();                                                      // it has not read the disk yet
        Assert.Equal(Harmless & ~AppPermissions.Console, Allowed(Harmless));
    }

    [Fact]
    public void WhenItCannotBeReadNothingIsAllowed()
    {
        _owner.IsConfigBroken = true;
        Assert.Equal(Status.DeviceError, _owner.Asking.Allowed(App, Harmless, out var allowed));
        Assert.Equal(AppPermissions.None, allowed);
        Assert.Equal(Status.DeviceError, Ask(1));
    }

    [Theory]
    [InlineData("blocked", PermissionState.Refused, PermissionState.NotDecided)]
    [InlineData("what is this", PermissionState.Refused, PermissionState.NotDecided)]
    [InlineData("may listen: " + Ports, PermissionState.NotDecided, PermissionState.Allowed)]
    [InlineData("may not listen: " + Ports, PermissionState.NotDecided, PermissionState.Refused)]
    public void WhatWasDecidedAboutTheNetworkBeforeStays(string old, PermissionState internet, PermissionState listening)
    {
        _owner.Stored["net.app/access"] = old;
        _owner.IsLoaded = false;
        Allowed(Harmless);
        Assert.Equal(old, _owner.Stored["net.app/access"]);
        _owner.IsLoaded = true;
        Allowed(Harmless);
        Assert.Equal(internet, State("", AppPermissions.NetworkInternet));
        Assert.Equal(listening, State(Ports));
        Assert.Equal("", _owner.Stored["net.app/access"]);
        // Once: what is decided from now on counts.
        Decide(AppPermissions.NetworkInternet, PermissionState.NotDecided);
        _owner.Restart();
        Allowed(Harmless);
        Assert.Equal(PermissionState.NotDecided, State("", AppPermissions.NetworkInternet));
    }

    [Theory]
    [InlineData("", PermissionState.NotDecided)]
    [InlineData("no", PermissionState.Refused)]
    [InlineData("no: " + Ports, PermissionState.Refused)]
    [InlineData("no: other", PermissionState.NotDecided)]
    [InlineData("yes 5: " + Ports, PermissionState.Allowed)]
    [InlineData("yes 5: other", PermissionState.NotDecided)]
    [InlineData("yes: " + Ports, PermissionState.Refused)]                           // what cannot be read is a no
    [InlineData("yes -5: " + Ports, PermissionState.Refused)]
    [InlineData("yes 9999999: " + Ports, PermissionState.Refused)]
    [InlineData("Yes 5: " + Ports, PermissionState.Refused)]
    public void ADecisionIsReadStrictly(string stored, PermissionState expected) => Assert.Equal(expected, Decision.Read(stored).For(Ports));

    [Fact]
    public void EachCallerHasItsOwnCalls()
    {
        Assert.Equal(Status.MissingRights, _owner.Deciding.Allowed(App, Harmless, out var allowed));
        Assert.Equal(AppPermissions.None, allowed);
        Assert.Equal(Status.MissingRights, _owner.Deciding.Ask(App, 1, AppPermissions.Listen, Ports, "May it?"));
        Assert.Equal(Status.MissingRights, _owner.Deciding.EndRun(1));
        Assert.Equal(Status.MissingRights, _owner.Asking.Decide(App, AppPermissions.Listen, Ports, PermissionState.Allowed));
        Assert.Equal(Status.MissingRights, _owner.Asking.StateOf(App, AppPermissions.Listen, Ports, out _));
        Assert.Equal(Status.InvalidArgument, _owner.Deciding.Decide(App, AppPermissions.Listen | AppPermissions.Time, Ports, PermissionState.Allowed));
        Assert.Equal(Status.InvalidArgument, _owner.Deciding.Decide(App, AppPermissions.Listen, Ports, PermissionState.AllowedOnce));
        Assert.Equal(Status.InvalidArgument, _owner.Asking.Ask(App, 1, AppPermissions.Time, Ports, "May it?"));
    }

    private AppPermissions Allowed(AppPermissions declared, string app = App)
    {
        Assert.Equal(Status.Ok, _owner.Asking.Allowed(app, declared, out var allowed));
        return allowed;
    }

    private Status Ask(ulong run, string what = Ports, string question = "May it?") => _owner.Asking.Ask(App, run, AppPermissions.Listen, what, question);

    private void Decide(AppPermissions permission, PermissionState state) => Assert.Equal(Status.Ok, _owner.Deciding.Decide(App, permission, Ports, state));

    private PermissionState State(string what, AppPermissions permission = AppPermissions.Listen)
    {
        Assert.Equal(Status.Ok, _owner.Deciding.StateOf(App, permission, what, out var state));
        return state;
    }
}
