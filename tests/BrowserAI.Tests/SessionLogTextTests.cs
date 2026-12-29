// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// What a session's line loses on its way into the shared log: the text that the session's own record does
/// not keep either.
/// </summary>
/// <remarks>
/// Each sample is spelled as <c>playwright-core</c> 1.67.0-alpha-2026-12-17 writes it in the text of an error.
/// </remarks>
internal sealed class SessionLogTextTests
{
    [Test]
    [Arguments("page.goto: Timeout 30000ms exceeded at https://person:hunter2@shop.example:8443/reset?token=hunter2#hunter2", "page.goto: Timeout 30000ms exceeded at https://shop.example:8443/...")]
    [Arguments("  - navigating to \"https://shop.example/reset?token=hunter2\", waiting until \"load\"", "  - navigating to \"https://shop.example/...\", waiting until \"load\"")]
    [Arguments("net::ERR_CONNECTION_REFUSED at http://localhost:3000/", "net::ERR_CONNECTION_REFUSED at http://localhost:3000/")]
    [Arguments("wss://live.example?key=hunter2 closed", "wss://live.example/... closed")]
    [Arguments("navigating to \"data:text/html,<p>hunter2</p>\"", "navigating to \"data:...")]
    [Arguments("Call log:\n  - → POST https://shop.example/pay\n    - x-api-key: hunter2\n    - content-type: text/plain\n  - ← 500 Error", "Call log:\n  - → POST https://shop.example/...\n    - x-api-key: ...\n    - content-type: ...\n  - ← 500 Error")]
    [Arguments("Cookie: sid=hunter2; theme=dark", "Cookie: ...")]
    [Arguments("\"authorization\": \"Bearer hunter2\"", "\"authorization\": ...")]
    [Arguments("  -   fill(\"hunter2\")\n  - waiting for element", "  -   fill(\"...\")\n  - waiting for element")]
    [Arguments("elementHandle.type(\"hunter2\nhunter2 (\"again\")\")\n  - done", "elementHandle.type(\"...\")\n  - done")]
    [Arguments("elementHandle.press(\"h\"", "elementHandle.press(\"...\")")]
    [Arguments("The browser of C:\\Users\\a\\session ended with exit code 9.", "The browser of C:\\Users\\a\\session ended with exit code 9.")]
    public async Task ASecretInAnUpstreamErrorIsNotWritten(string text, string written) =>
        await Assert.That(SessionLogText.WithoutSecrets(text)).IsEqualTo(written);
}
