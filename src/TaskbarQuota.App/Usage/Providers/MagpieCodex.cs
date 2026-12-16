using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaskbarQuota.Usage.Providers;

// The order in Magpie's JSON can change on refresh. Slot identity is independent of order and plan.
internal static class MagpieCodex
{
    internal static string Mapping => Path.Combine(AppStorage.AppDataDirectory, "codex-slots.json");
    internal static bool Enabled => File.Exists(Mapping);
    internal static ProviderFetchResult Read()
    {
        var now = DateTimeOffset.Now;
        try
        {
            var slots = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Mapping));
            if (slots is { Length: 2 } && slots[0] != slots[1])
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "magpie", "quotas.json");
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var json = JsonDocument.Parse(file);
                return Parse(json.RootElement, slots, now);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return Unavailable(now);
    }

    private static RateWindow Missing(int slot, string reason = "待更新") =>
        new(0, label: $"{(slot == 0 ? "①" : "②")} {reason}") { IsIncluded = false };

    private static ProviderFetchResult Unavailable(DateTimeOffset now) =>
        new(new UsageSnapshot(Missing(0)).WithSecondary(Missing(1)), "Magpie", now);

    internal static ProviderFetchResult Parse(JsonElement root, string[] slots, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object) return Unavailable(now);
        RateWindow[] rows = [Missing(0), Missing(1)];
        DateTimeOffset oldest = now;
        foreach (var item in root.EnumerateObject())
        {
            if (!item.Name.StartsWith("codex/", StringComparison.Ordinal)) continue;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Name)));
            int slot = Array.IndexOf(slots, hash);
            if (slot < 0) continue;
            var entry = item.Value;
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("quota", out var quota) ||
                quota.ValueKind != JsonValueKind.Object || !quota.TryGetProperty("provider", out var provider) ||
                provider.ValueKind != JsonValueKind.String || !provider.ValueEquals("codex") ||
                !quota.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Array) continue;
            if (!quota.TryGetProperty("readAt", out var stamp) && !entry.TryGetProperty("at", out stamp)) continue;
            if (stamp.ValueKind != JsonValueKind.String || !stamp.TryGetDateTimeOffset(out var readAt)) continue;
            if (now - readAt > TimeSpan.FromMinutes(15) || readAt > now.AddMinutes(1))
            {
                rows[slot] = Missing(slot, "已過期");
                continue;
            }
            string plan = quota.TryGetProperty("plan", out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() switch { "pro" => "Pro ", "prolite" or "pro_lite" => "Pro Lite ", _ => "" } : "";
            foreach (var w in windows.EnumerateArray())
            {
                if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("name", out var name) ||
                    name.ValueKind != JsonValueKind.String || !name.ValueEquals("7 days") ||
                    !w.TryGetProperty("used", out var u) || u.ValueKind != JsonValueKind.Number ||
                    !u.TryGetDouble(out var used) || !(used >= 0 && used <= 100) ||
                    !w.TryGetProperty("resetsAt", out var r) || r.ValueKind != JsonValueKind.String ||
                    !r.TryGetDateTimeOffset(out var reset) || reset <= now) continue;
                rows[slot] = new RateWindow(used, 10080, reset, CodexProvider.FormatResetCountdown(reset),
                    $"{(slot == 0 ? "①" : "②")} {plan}週額度");
                if (readAt < oldest) oldest = readAt;
                break;
            }
        }
        return new ProviderFetchResult(new UsageSnapshot(rows[0]).WithSecondary(rows[1]), "Magpie", oldest);
    }
}
