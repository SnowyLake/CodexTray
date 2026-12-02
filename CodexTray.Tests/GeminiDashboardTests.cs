using CodexTray.App;
using CodexTray.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexTray.Tests;

internal static class GeminiDashboardTests
{
    internal static Task RunAsync()
    {
        CheckDiagnosticsRedaction();
        CheckManualRefreshPageTracking();
        CheckStatusAndTierBindings();
        return Task.CompletedTask;
    }

    private static void CheckDiagnosticsRedaction()
    {
        const string sentinel = "SENSITIVE_OAUTH_LEAK_TOKEN";
        DateTimeOffset now = new(2026, 11, 19, 15, 0, 0, TimeSpan.FromHours(8));
        string safeError = UsageDiagnostics.Error(new InvalidOperationException(sentinel));
        Check(!safeError.Contains(sentinel, StringComparison.Ordinal), "generic error formatting redacts exception message");

        TrayPopupViewModel vm = new(new AppSettings(), () => Task.CompletedTask);
        vm.UpdateGeminiTokenCost(new TokenCostStatistics { LastTwentyFourHours = new TokenCostSummary { TotalTokens = 100 } });
        vm.UpdateGeminiDashboard(new GeminiUsageDashboard
        {
            Snapshot = new GeminiUsageSnapshot { UpdatedAt = now },
            StatusMessage = "Authentication failed; sign in to Antigravity CLI and refresh.",
        });
        Check(vm.GeminiStatusTooltip != null && !vm.GeminiStatusTooltip.Contains(sentinel, StringComparison.Ordinal), "failure tooltip is enabled and redacted");
        string diagnostics = vm.BuildDiagnostics(PageItem.Gemini);
        Check(diagnostics.Contains("Authentication", StringComparison.Ordinal) && !diagnostics.Contains(sentinel, StringComparison.Ordinal),
            "copied diagnostics classify auth failure safely");

        vm.UpdateGeminiDashboard(new GeminiUsageDashboard
        {
            Snapshot = new GeminiUsageSnapshot
            {
                UpdatedAt = now,
                IsAvailable = true,
                GeminiWeekly = new UsageLimit { WindowMinutes = 10080, RemainingPercent = 60 },
                PartnerFiveHour = new UsageLimit { WindowMinutes = 300, RemainingPercent = 40 },
            },
            StatusMessage = string.Empty,
        });
        Check(vm.GeminiStatusTooltip == null, "successful Gemini refresh clears failure tooltip");
        Check(vm.GeminiSessionQuota.PercentText == "N/A", "missing Gemini session shows N/A on the large card");
        Check(vm.GeminiSecondaryQuotaPager.IsFirstVisible && vm.GeminiSecondaryQuotaPager.HasMultiplePages && !vm.GeminiSecondaryQuotaPager.HasThirdPage && vm.GeminiWeeklyQuota.PercentText == "60%" && vm.GeminiPartnerSessionQuota.PercentText == "40%",
            "secondary card shows Gemini weekly first and partner session second when partner weekly is absent");
        vm.UpdateGeminiDashboard(new GeminiUsageDashboard
        {
            Snapshot = new GeminiUsageSnapshot
            {
                UpdatedAt = now,
                IsAvailable = true,
                PartnerFiveHour = new UsageLimit { WindowMinutes = 300, RemainingPercent = 40 },
            },
            StatusMessage = string.Empty,
        });
        Check(vm.GeminiSecondaryQuotaPager.IsSecondVisible && !vm.GeminiSecondaryQuotaPager.HasMultiplePages && vm.GeminiPartnerSessionQuota.PercentText == "40%",
            "a lone partner session opens directly on the secondary card");
        vm.UpdateGeminiDashboard(GeminiUsageDashboard.Empty);
        Check(vm.GeminiSessionQuota.PercentText == "N/A" && vm.GeminiWeeklyQuota.PercentText == "N/A" && vm.GeminiPartnerSessionQuota.PercentText == "N/A" && vm.GeminiPartnerWeeklyQuota.PercentText == "N/A",
            "unavailable quotas clear previously visible windows");
    }

    private static void CheckManualRefreshPageTracking()
    {
        RefreshRequests requests = new();
        requests.Add(PageItem.All, manual: false);
        requests.Add(PageItem.Apis, "card-1", manual: true);
        RefreshRequest batch = requests.Take()!;
        Check((batch.ManualPages & PageItem.Apis) != 0 && (batch.ManualPages & PageItem.Gemini) == 0,
            "manual refresh flag is tracked per page");
    }

    private static void CheckStatusAndTierBindings()
    {
        DateTimeOffset now = new(2026, 11, 19, 17, 0, 0, TimeSpan.FromHours(8));
        Exception? staError = null;
        Thread sta = new(() =>
        {
            TrayPopupWindow? window = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                TrayPopupViewModel vm = new(new AppSettings(), () => Task.CompletedTask);
                vm.ShowGemini();
                window = new(vm);
                FrameworkElement content = (FrameworkElement)window.Content;
                content.Measure(new Size(window.Width, window.Height));
                content.Arrange(new Rect(0, 0, window.Width, window.Height));
                content.UpdateLayout();
                TextBlock statusText = (TextBlock)window.FindName("GeminiUpdatedAtTextBlock")!;
                Border badge = (Border)window.FindName("GeminiPlanBadge")!;
                TextBlock badgeText = (TextBlock)badge.Child;
                Brush inactiveBrush = badge.BorderBrush;
                vm.UpdateGeminiDashboard(new GeminiUsageDashboard
                {
                    Snapshot = new GeminiUsageSnapshot { UpdatedAt = now },
                    StatusMessage = "Sign in to Antigravity CLI",
                });
                content.UpdateLayout();
                AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(statusText);
                string helpText = peer?.GetHelpText() ?? string.Empty;
                Check(helpText.Contains("Sign in to Antigravity CLI", StringComparison.Ordinal),
                    $"status TextBlock automation peer exposes failure HelpText (actual: '{helpText}')");

                SetTier("Google AI Pro");
                Check(string.IsNullOrEmpty(peer?.GetHelpText()), "status TextBlock automation peer clears HelpText on success");
                string verified = now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                Check(badgeText.Text == "PRO" && !ReferenceEquals(badge.BorderBrush, inactiveBrush) && badge.ToolTip is string tooltip
                    && tooltip.Contains("Google AI Pro") && tooltip.Contains(verified), "badge shows the tier and its own verification time");
                vm.UpdateGeminiTokenCost(null, "Local data unavailable");
                Check(badgeText.Text == "PRO", "local cost updates preserve the tier");
                SetTier("Enterprise Pro");
                Check(badgeText.Text == "ENTERPRISE PRO", "a distinct tier containing Pro keeps its full label");
                SetTier(null);
                Check(badgeText.Text == "UNKNOWN" && badge.ToolTip == null && ReferenceEquals(badge.BorderBrush, inactiveBrush), "a missing tier clears the previous badge and timestamp");

                void SetTier(string? name)
                {
                    vm.UpdateGeminiDashboard(new GeminiUsageDashboard
                    {
                        Snapshot = new GeminiUsageSnapshot { UpdatedAt = now, IsAvailable = true, SubscriptionTier = name == null ? null : new(name, now) },
                        StatusMessage = string.Empty,
                    });
                    content.UpdateLayout();
                }
            }
            catch (Exception exception)
            {
                staError = exception;
            }
            finally
            {
                window?.Close();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (staError != null)
        {
            throw staError;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
