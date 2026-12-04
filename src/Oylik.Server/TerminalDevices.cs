using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Oylik.Contracts;

namespace Oylik.Server;

/// <summary>
/// Agent yuborgan terminal voqealari: voqeadagi DeviceId (agent: <c>hik-terminal:{seriya}</c> dan deterministik) — Devices
/// jadvalida terminal qatori avtomatik yaratiladi (telefon emas: TokenHash — <see cref="TokenPrefix"/> bilan, hech qanday
/// Bearer token unga mos kelmaydi). Desktop ro'yxatni oladi — Davomat ekranida manba nomi terminal bo'ladi, voqea «Qo'lda» emas.
/// </summary>
public static class TerminalDevices
{
    /// <summary>Telefon token xeshi (SHA-256 hex) hech qachon ':' saqlamaydi — terminal qatori bilan to'qnashmaydi.</summary>
    public const string TokenPrefix = "terminal:";

    public const string DefaultName = "Terminal";

    public static bool IsTerminal(Device d) => d.TokenHash.StartsWith(TokenPrefix, StringComparison.Ordinal);

    /// <summary>Agent bilan bir xil: <c>MD5("hik-terminal:{seriya}")</c>.</summary>
    public static Guid IdOf(string serial) => new(MD5.HashData(Encoding.UTF8.GetBytes($"hik-terminal:{serial}")));

    /// <summary>
    /// Voqealardagi DeviceId'lar uchun terminal qatorlari: yo'q bo'lsa yaratiladi, bor bo'lsa LastSeenAt yangilanadi.
    /// Qaytaradi: voqeaga yozish mumkin bo'lgan Id'lar (boshqa o'rnatmaning qurilmasi yoki telefon Id'si — rad, null yoziladi)
    /// va ro'yxat o'zgardimi (Nudge(Devices) uchun).
    /// </summary>
    public static async Task<(HashSet<Guid> Allowed, bool Changed)> EnsureAsync(
        ServerDb db, Caller caller, IEnumerable<Guid> deviceIds, DateTimeOffset now)
    {
        var ids = deviceIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var allowed = new HashSet<Guid>();
        if (ids.Count == 0)
            return (allowed, false);

        var existing = await db.Devices.Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id);
        var status = await LastStatusAsync(db, caller);
        var changed = false;
        foreach (var id in ids)
        {
            if (existing.TryGetValue(id, out var device))
            {
                if (device.InstallationId != caller.InstallationId || !IsTerminal(device))
                    continue; // begona qurilma yoki telefon — agent unga voqea yoza olmaydi
                device.LastSeenAt = now;
                if (device.Name == DefaultName && NameFor(id, status) is { } better)
                {
                    device.Name = better;
                    changed = true;
                }
                allowed.Add(id);
                continue;
            }
            db.Devices.Add(new Device
            {
                Id = id,
                InstallationId = caller.InstallationId,
                Name = NameFor(id, status) ?? DefaultName,
                TokenHash = TokenPrefix + id.ToString("N"),
                PairedAt = now,
                LastSeenAt = now,
            });
            allowed.Add(id);
            changed = true;
        }
        return (allowed, changed);
    }

    private static async Task<TerminalStatusDto?> LastStatusAsync(ServerDb db, Caller caller)
    {
        if (caller.ApiKeyId is not { } agentId)
            return null;
        var json = await db.TerminalStatuses.AsNoTracking()
            .Where(s => s.InstallationId == caller.InstallationId && s.AgentId == agentId)
            .Select(s => s.Json)
            .FirstOrDefaultAsync();
        try
        {
            return json is null ? null : JsonSerializer.Deserialize<TerminalStatusDto>(json, Api.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Agentning oxirgi holatidagi terminal shu qurilma bo'lsa: «Terminal DS-K1T343MX · seriya».</summary>
    private static string? NameFor(Guid id, TerminalStatusDto? status)
    {
        if (status?.Serial is not { Length: > 0 } serial || IdOf(serial) != id)
            return null;
        var name = string.IsNullOrWhiteSpace(status.Model) ? $"{DefaultName} {serial}" : $"{DefaultName} {status.Model} · {serial}";
        return name.Length <= 100 ? name : name[..100];
    }
}
