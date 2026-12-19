using AIUsageWidget.Models;
using AIUsageWidget.Services;
using Xunit;

namespace AIUsageWidget.Tests;

public class ProviderParserTests
{
    [Fact]
    public void Antigravity_ParsesLiveWeeklyBucketSchema()
    {
        const string json = """
        {
          "conversation_id": "",
          "status": "SUCCESS",
          "command": {
            "name": "usage",
            "data": {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    {
                      "id": "gemini-weekly",
                      "name": "Weekly Limit Remaining",
                      "description": "You have used some of your weekly limit.",
                      "window": "weekly",
                      "remaining_fraction": 0.9595487713813782,
                      "reset_time": "2026-12-26T09:14:17Z"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

        var now = DateTimeOffset.Parse("2026-12-19T09:14:17Z");
        var snap = AntigravityProvider.ParseUsageJson(json, now);

        Assert.Equal(ProviderStatus.Ok, snap.Status);
        Assert.Single(snap.Windows);
        Assert.Equal("Weekly Limit", snap.Windows[0].Label);
        Assert.InRange(snap.Windows[0].RemainingPercent, 95.9, 96.0);
        Assert.Equal(DateTimeOffset.Parse("2026-12-26T09:14:17Z"), snap.Windows[0].ResetsAt);
    }

    [Fact]
    public void Antigravity_HandlesWorkspaceInformationalResponseWithoutBuckets()
    {
        const string json = """
        {
          "status": "SUCCESS",
          "command": {
            "name": "usage",
            "data": {
              "description": "Gemini Teams Quota active.",
              "groups": []
            }
          }
        }
        """;

        var snap = AntigravityProvider.ParseUsageJson(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderStatus.Ok, snap.Status);
        Assert.Empty(snap.Windows);
        Assert.Contains("Teams Quota", snap.Message);
    }

    [Fact]
    public void Codex_ParsesFreeTierMonthlyWindowRpc()
    {
        const string json = """
        {
          "id": 2,
          "result": {
            "ordinaryUsageAllowed": true,
            "rateLimits": {
              "limitId": "codex",
              "limitName": null,
              "primary": {
                "usedPercent": 12.5,
                "windowDurationMins": 43200,
                "resetsAt": 1800263643
              },
              "secondary": null,
              "credits": { "hasCredits": false, "unlimited": false, "balance": null },
              "planType": "free"
            }
          }
        }
        """;

        var snap = CodexProvider.ParseRateLimitsRpc(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderStatus.Ok, snap.Status);
        Assert.Equal("Free", snap.PlanLabel);
        Assert.Single(snap.Windows);
        Assert.Equal("Monthly Limit", snap.Windows[0].Label);
        Assert.Equal(87.5, snap.Windows[0].RemainingPercent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800263643), snap.Windows[0].ResetsAt);
    }

    [Fact]
    public void Codex_ParsesDualWindowPlusPlanRpc()
    {
        const string json = """
        {
          "id": 2,
          "result": {
            "rateLimits": {
              "limitId": "codex",
              "primary": { "usedPercent": 35, "windowDurationMins": 300, "resetsAt": 1800000000 },
              "secondary": { "usedPercent": 60, "windowDurationMins": 10080, "resetsAt": 1800500000 },
              "planType": "plus"
            }
          }
        }
        """;

        var snap = CodexProvider.ParseRateLimitsRpc(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderStatus.Ok, snap.Status);
        Assert.Equal("Plus", snap.PlanLabel);
        Assert.Equal(2, snap.Windows.Count);
        Assert.Equal("5h Limit", snap.Windows[0].Label);
        Assert.Equal(65, snap.Windows[0].RemainingPercent);
        Assert.Equal("Weekly Limit", snap.Windows[1].Label);
        Assert.Equal(40, snap.Windows[1].RemainingPercent);
    }

    [Fact]
    public void Codex_ParsesSessionJsonlFallbackLine()
    {
        const string line = """
        {"timestamp":"2026-12-19T08:00:00Z","payload":{"rate_limits":{"plan_type":"pro","primary":{"used_percent":20,"window_minutes":300,"resets_at":1800000000}}}}
        """;

        var snap = CodexProvider.ParseSessionJsonlLine(line, DateTimeOffset.UtcNow);

        Assert.NotNull(snap);
        Assert.Equal(ProviderStatus.Stale, snap!.Status);
        Assert.Equal("Pro", snap.PlanLabel);
        Assert.Single(snap.Windows);
        Assert.True(snap.Windows[0].IsStale);
        Assert.Equal(80, snap.Windows[0].RemainingPercent);
    }

    [Fact]
    public void Claude_InvertsUsedPercentageAndDetectsStaleness()
    {
        const string json = """
        {
          "updated_at": "2026-12-19T09:00:00Z",
          "five_hour": { "used_percentage": 34, "resets_at": 1797685000 },
          "seven_day": { "used_percentage": 12.5, "resets_at": 1798200000 }
        }
        """;

        var freshSnap = ClaudeSnapshotProvider.ParseSnapshotJson(json, DateTimeOffset.Parse("2026-12-19T09:05:00Z"));
        Assert.Equal(ProviderStatus.Ok, freshSnap.Status);
        Assert.Equal(2, freshSnap.Windows.Count);
        Assert.Equal(66, freshSnap.Windows[0].RemainingPercent);
        Assert.Equal(87.5, freshSnap.Windows[1].RemainingPercent);
        Assert.False(freshSnap.Windows[0].IsStale);

        var staleSnap = ClaudeSnapshotProvider.ParseSnapshotJson(json, DateTimeOffset.Parse("2026-12-19T10:05:00Z"));
        Assert.Equal(ProviderStatus.Stale, staleSnap.Status);
        Assert.True(staleSnap.Windows[0].IsStale);
    }

    [Fact]
    public void TimeFormatter_FormatsDurationsAndCountdowns()
    {
        var now = DateTimeOffset.Parse("2026-12-19T09:00:00Z");
        Assert.Equal("7d 0h", TimeFormatter.FormatCountdown(now.AddDays(7), now));
        Assert.Equal("2h 15m", TimeFormatter.FormatCountdown(now.AddHours(2).AddMinutes(15), now));
        Assert.Equal("5h Limit", TimeFormatter.FormatWindowDuration(300));
        Assert.Equal("Weekly Limit", TimeFormatter.FormatWindowDuration(10080));
        Assert.Equal("Monthly Limit", TimeFormatter.FormatWindowDuration(43200));
    }

    [Fact]
    public void UpdateService_ParsesNewerReleaseAndIgnoresSameOrOlder()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/Daebug/ai-usage-widget/releases/tag/v1.2.0",
          "body": "Bug fixes",
          "assets": [
            {
              "name": "AIUsageWidget.exe",
              "size": 75000000,
              "browser_download_url": "https://example.com/AIUsageWidget.exe"
            },
            {
              "name": "AIUsageWidget.exe.sha256",
              "size": 84,
              "browser_download_url": "https://example.com/AIUsageWidget.exe.sha256"
            }
          ]
        }
        """;

        var newer = UpdateService.ParseReleaseJson(json, "1.0.0");
        Assert.NotNull(newer);
        Assert.Equal("1.2.0", newer!.Version);
        Assert.Equal("https://example.com/AIUsageWidget.exe", newer.DownloadUrl);
        Assert.Equal("https://example.com/AIUsageWidget.exe.sha256", newer.Sha256Url);

        Assert.Null(UpdateService.ParseReleaseJson(json, "1.2.0"));
        Assert.Null(UpdateService.ParseReleaseJson(json, "1.3.0"));
    }

    [Fact]
    public void UpdateService_SkipsDraftAndPrerelease()
    {
        const string draftJson = """{"tag_name":"v2.0.0","draft":true,"prerelease":false,"assets":[{"name":"AIUsageWidget.exe","browser_download_url":"https://example.com/a.exe"}]}""";
        const string preJson = """{"tag_name":"v2.0.0","draft":false,"prerelease":true,"assets":[{"name":"AIUsageWidget.exe","browser_download_url":"https://example.com/a.exe"}]}""";

        Assert.Null(UpdateService.ParseReleaseJson(draftJson, "1.0.0"));
        Assert.Null(UpdateService.ParseReleaseJson(preJson, "1.0.0"));
    }

    [Fact]
    public void UpdateService_NormalizesVersionsAndVerifiesSha256()
    {
        Assert.Equal("1.0.2", UpdateService.NormalizeVersionString("v1.0.2+abc123"));
        Assert.True(UpdateService.IsNewerVersion("v1.0.1", "1.0.0"));
        Assert.False(UpdateService.IsNewerVersion("v1.0.0+xyz", "1.0.0"));

        const string sampleHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        Assert.True(UpdateService.VerifySha256Text($"{sampleHash}  AIUsageWidget.exe", sampleHash));
        Assert.True(UpdateService.VerifySha256Text(sampleHash.ToUpperInvariant(), sampleHash));
        Assert.False(UpdateService.VerifySha256Text("deadbeef  AIUsageWidget.exe", sampleHash));
    }
}
