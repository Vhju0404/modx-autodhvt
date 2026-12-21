using System;
using System.Text.Json;

internal readonly struct FontMetricsReader
{
    private readonly float ascent, descent, lineSpacing;
    private readonly byte present, numeric;

    private FontMetricsReader(float ascent, float descent, float lineSpacing, byte present, byte numeric)
    {
        this.ascent = ascent; this.descent = descent; this.lineSpacing = lineSpacing;
        this.present = present; this.numeric = numeric;
    }

    internal float Ascent => Get(1, ascent);
    internal float Descent => Get(2, descent);
    internal float LineSpacing => Get(4, lineSpacing);

    private float Get(byte bit, float value)
    {
        if ((present & bit) == 0) throw new System.Collections.Generic.KeyNotFoundException("Missing font metric.");
        if ((numeric & bit) == 0) throw new InvalidOperationException("Font metric is not a single-precision number.");
        return value;
    }

    internal static FontMetricsReader Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("Font metadata must be an object.");
        float ascent = 0, descent = 0, spacing = 0;
        byte present = 0, numeric = 0;
        bool complete = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) { complete = true; break; }
            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException("Expected a font property.");
            byte bit = reader.ValueTextEquals("ascent"u8) ? (byte)1 : reader.ValueTextEquals("descent"u8) ? (byte)2
                : reader.ValueTextEquals("lineSpacing"u8) ? (byte)4 : (byte)0;
            if (!reader.Read()) throw new JsonException("Missing font property value.");
            if (bit != 0)
            {
                present |= bit;
                numeric = (byte)(numeric & ~bit);
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetSingle(out float value))
                {
                    numeric |= bit;
                    if (bit == 1) ascent = value;
                    else if (bit == 2) descent = value;
                    else spacing = value;
                }
            }
            reader.Skip();
        }
        if (!complete || reader.Read()) throw new JsonException("Invalid font metadata tail.");
        return new FontMetricsReader(ascent, descent, spacing, present, numeric);
    }
}
