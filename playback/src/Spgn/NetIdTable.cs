using System.Globalization;

namespace Spgn;

/// <summary>
/// The content-ID vocabulary a tape was recorded with (record kind 11). Model IDs inside action and choice
/// payloads are written as a category net ID and an entry net ID with these bit widths, so payloads must be
/// decoded against this table rather than the running game's, which shifts whenever content or mods change.
/// The table has no property-name section.
/// </summary>
public sealed class NetIdTable
{
    public string? GameVersion { get; private set; }
    public uint? Hash { get; private set; }
    public int EntryIdBits { get; private set; }
    public int CategoryIdBits { get; private set; }
    public int EpochIdBits { get; private set; }
    public List<string> Categories { get; } = new();
    public List<string> Entries { get; } = new();
    public List<string> Epochs { get; } = new();

    public static NetIdTable Parse(string text)
    {
        var table = new NetIdTable();
        List<string>? section = null;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                foreach (string token in line.TrimStart('#').Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = token.IndexOf('=');
                    if (eq < 0) continue;
                    string key = token[..eq], value = token[(eq + 1)..];
                    switch (key)
                    {
                        case "game_version": table.GameVersion = value; break;
                        case "hash" when value.StartsWith("0x"):
                            table.Hash = uint.Parse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            break;
                        case "entry_id_bits": table.EntryIdBits = int.Parse(value, CultureInfo.InvariantCulture); break;
                        case "category_id_bits": table.CategoryIdBits = int.Parse(value, CultureInfo.InvariantCulture); break;
                        case "epoch_id_bits": table.EpochIdBits = int.Parse(value, CultureInfo.InvariantCulture); break;
                    }
                }
                continue;
            }
            switch (line)
            {
                case "CATEGORIES": section = table.Categories; continue;
                case "ENTRIES": section = table.Entries; continue;
                case "EPOCHS": section = table.Epochs; continue;
            }
            int sep = line.IndexOf(" : ", StringComparison.Ordinal);
            if (section == null || sep < 0) continue;
            int id = int.Parse(line[..sep], CultureInfo.InvariantCulture);
            if (id != section.Count)
                throw new FormatException($"Net-ID table is not dense: expected ID {section.Count}, found {id}.");
            section.Add(line[(sep + 3)..]);
        }
        return table;
    }

    public string? Category(int id) => id >= 0 && id < Categories.Count ? Categories[id] : null;

    public string? Entry(int id) => id >= 0 && id < Entries.Count ? Entries[id] : null;
}
