// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// From a click on an update toast to a tab on the page it names: the start the toast activator
/// makes, the page name that start hands the background, and the page that name opens.
/// </summary>
/// <remarks>
/// The activator makes a person's start for the page, as a click in the Start Menu does for the
/// status page, so a click ends on the same page whether or not a background is running.
/// </remarks>
internal sealed class ToastPageStartTests
{
    /// <summary>
    /// <c>--update</c>, <c>--changelog</c> and <c>--sessions</c> are a person's starts, each for its own
    /// page, and the activator's page names are the arguments that make them.
    /// </summary>
    [Test]
    public async Task EachToastPageIsAPersonsStartForAPageOfItsOwn()
    {
        (string Page, string Argument, PageKind Kind)[] pages =
        [
            ("update", "--update", PageKind.Update),
            ("changelog", "--changelog", PageKind.Changelog),
            ("sessions", "--sessions", PageKind.Sessions),
        ];

        foreach (var (page, argument, kind) in pages)
        {
            var arguments = StartModes.ArgumentsFor(page);

            await Assert.That(string.Join(" ", arguments)).IsEqualTo(argument);
            await Assert.That(BrowserAI.Page.Start.Program.PageNameOf(arguments)).IsEqualTo(page);
            await Assert.That(PageNames.Parse(BrowserAI.Page.Start.Program.PageNameOf(arguments))).IsEqualTo(kind);
            await Assert.That(PageNames.Of(kind)).IsEqualTo(page);
        }

        // A page name the activator does not know becomes a start with no argument, which opens the
        // status page.
        await Assert.That(StartModes.ArgumentsFor("nonsense")).IsEmpty();
        await Assert.That(BrowserAI.Page.Start.Program.PageNameOf(StartModes.ArgumentsFor("nonsense"))).IsNull();
        await Assert.That(PageNames.Parse(null)).IsEqualTo(PageKind.Status);
    }

    /// <summary>
    /// A click that Windows did not hand over, or that asks for nothing this BrowserAI knows, is told to the
    /// person, who sees nothing happen otherwise. Every other click does what it asks for and shows no box.
    /// </summary>
    [Test]
    public async Task AClickThatDidNotArriveIsToldToThePerson()
    {
        const string Lost = "BrowserAI was started by a click on its notification and could not tell what was clicked."
            + "\n\nStart BrowserAI from the Start Menu. Its page shows what the notification was about.";

        await Assert.That(WhyNoPage.OfAClick(null)?.Text).IsEqualTo(Lost);
        await Assert.That(WhyNoPage.OfAClick(new ToastClick(ToastAction.None, "1.2.0"))?.Text).IsEqualTo(Lost);

        foreach (var known in Enum.GetValues<ToastAction>().Where(static action => action is not ToastAction.None))
        {
            await Assert.That(WhyNoPage.OfAClick(new ToastClick(known, "1.2.0"))).IsNull().Because($"{known}");
        }
    }
}
