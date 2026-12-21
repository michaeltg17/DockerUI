namespace Api.Features.Settings;

/// <summary>
/// One member of a card's settings, as a request asked for it. The value exists only when the request
/// named that member: a null <see cref="SettingsMember"/> argument means the request said nothing about
/// it and nothing about it changes. <see cref="Value"/> is what the member holds — a string to write, or
/// null to remove the override so the card falls back to what its runtime resolves. Those three cases
/// are JSON Merge Patch (RFC 7386), which is also how the settings file itself spells them: an absent
/// member, a value, and a member set to null.
/// </summary>
/// <param name="Value">The text the member carries, or null to remove it.</param>
internal readonly record struct SettingsMember(string? Value);
