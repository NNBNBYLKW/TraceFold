namespace TraceFold.Media.Application.Spaces;

/// <summary>Logical identity, independent of paths, names and AppInstance routing.</summary>
public readonly record struct SpaceId
{
    public SpaceId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("space.id_empty", nameof(value));
        }

        Value = value;
    }

    public Guid Value { get; }

    public bool IsAssigned => Value != Guid.Empty;

    public static bool TryParse(string? text, out SpaceId id)
    {
        id = default;
        if (!Guid.TryParseExact(text, "D", out Guid value)
            || value == Guid.Empty
            || !StringComparer.Ordinal.Equals(text, value.ToString("D")))
        {
            return false;
        }

        id = new SpaceId(value);
        return true;
    }

    public static SpaceId Parse(string text) =>
        TryParse(text, out SpaceId id)
            ? id
            : throw new FormatException("space.id_invalid");

    public override string ToString() => Value.ToString("D");
}

public enum SpaceIdentityState
{
    LegacyUnassigned,
    Assigned
}
