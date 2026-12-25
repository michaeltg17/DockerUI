namespace DockerUI.Api.Features.Settings;

/// <summary>
/// One member of a card's settings, as a request asked for it. The value exists only when the request
/// named that member: a null <see cref="SettingsMember{TValue}"/> argument means the request said nothing
/// about it and nothing about it changes. <see cref="Value"/> is what the member holds — a value to
/// write, or null to remove the override so the card falls back to what its runtime resolves. Those
/// three cases are JSON Merge Patch (RFC 7386), which is also how the settings file itself spells them:
/// an absent member, a value, and a member set to null.
/// </summary>
/// <typeparam name="TValue">
/// The member's own type as the settings file holds it — <c>string?</c> for a name, an icon or a url,
/// <c>int?</c> for a color. It carries the null itself, so the three cases are the same shape for text
/// and for a number, which is why one type describes them.
/// </typeparam>
/// <param name="Value">What the member carries: a value to write, or null to remove the override.</param>
internal readonly record struct SettingsMember<TValue>(TValue Value);
