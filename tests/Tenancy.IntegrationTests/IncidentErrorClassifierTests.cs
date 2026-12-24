using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The failure classifier is a pure table over the first cleaned error line and the failed locator's match/action.</summary>
public sealed class IncidentErrorClassifierTests
{
    [Theory]
    [InlineData(null, null, null, "other")]
    [InlineData("", null, null, "other")]
    [InlineData("   ", null, null, "other")]
    [InlineData("Error: locator.click: Target page, context or browser has been closed", "none", "click", "page_closed")]
    [InlineData("Error: browser has been closed", null, null, "page_closed")]
    [InlineData("Error: Target closed", null, null, "page_closed")]
    [InlineData("Error: Page crashed", null, null, "page_closed")]
    [InlineData("Error: Target crashed", null, null, "page_closed")]
    [InlineData("Error: locator.click: Error: strict mode violation: getByRole('button', { name: 'Save' }) resolved to 2 elements:", "many", "click", "strict_mode_violation")]
    [InlineData("Error: page.goto: net::ERR_UNSAFE_PORT at https://example.test/", null, null, "navigation")]
    [InlineData("Error: frame.reload: boom", null, null, "navigation")]
    [InlineData("Error: page.waitForURL: Timeout 500ms exceeded", "none", "waitForURL", "navigation")]
    [InlineData("Error: page.setContent: bad", null, null, "navigation")]
    [InlineData("Error: failed: NS_ERROR_CONNECTION_REFUSED", null, null, "navigation")]
    [InlineData("Error: page.goto: Timeout 30000ms exceeded.", "none", "goto", "navigation")]
    [InlineData("Error: expect(locator).toBeVisible() failed", "none", "toBeVisible", "locator_not_found")]
    [InlineData("Error: expect(locator).toBeVisible() failed", "many", "toBeVisible", "strict_mode_violation")]
    [InlineData("Error: expect(locator).toBeVisible() failed", "one", "toBeVisible", "assertion_mismatch")]
    [InlineData("Error: expect(locator).toBeVisible() failed", null, "toBeVisible", "assertion_mismatch")]
    [InlineData("Error: expect(locator).toBeVisible() failed", "none", null, "assertion_mismatch")]
    [InlineData("Error: expect(locator).toBeVisible() failed", "none", "click", "assertion_mismatch")]
    [InlineData("Error: expect(locator).not.toBeVisible() failed", "none", "toBeVisible", "assertion_mismatch")]
    [InlineData("Error: expect(locator).toHaveCount(2) failed", "none", "toHaveCount", "assertion_mismatch")]
    [InlineData("Error: expect(locator).toHaveCount(2) failed", "many", "toHaveCount", "assertion_mismatch")]
    [InlineData("Error: expect(locator).toBeHidden() failed", "none", "toBeHidden", "assertion_mismatch")]
    [InlineData("Error: expect(page).toBeVisible() failed", "none", "toBeVisible", "assertion_mismatch")]
    [InlineData("Error: expect(page).toBeVisible() failed", "many", "toBeVisible", "strict_mode_violation")]
    [InlineData("Error: expect(received).toBe(expected) // Object.is equality", "none", "click", "assertion_mismatch")]
    [InlineData("Test timeout of 3000ms exceeded.", "none", "click", "locator_not_found")]
    [InlineData("Test timeout of 3000ms exceeded.", "many", "click", "timeout")]
    [InlineData("Test timeout of 3000ms exceeded.", null, null, "timeout")]
    [InlineData("Error: locator.click: Test timeout of 3000ms exceeded.", "none", "click", "locator_not_found")]
    [InlineData("Error: locator.click: Test timeout of 3000ms exceeded.", "none", "fill", "timeout")]
    [InlineData("TimeoutError: locator.click: Timeout 300ms exceeded.", "none", "click", "locator_not_found")]
    [InlineData("TimeoutError: locator.click: Timeout 300ms exceeded.", "many", "click", "timeout")]
    [InlineData("Error: elementHandle.hover: Timeout 100ms exceeded.", "none", "hover", "locator_not_found")]
    [InlineData("TimeoutError: waiting for selector", "none", null, "timeout")]
    [InlineData("Error: unexpected failure", "none", "click", "other")]
    public void Classify_Table(string? line, string? match, string? action, string expected)
    {
        IncidentErrorClassifier.Classify(line, match, action).ShouldBe(expected);
    }
}
