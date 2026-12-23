namespace ShinobiSave.Core;

[Flags]
public enum UnlockCategory
{
    None       = 0,
    Cosmetics  = 1,
    Hair       = 2,
    Weapons    = 4,
    Masters    = 8,
    DlcMasters = 16,
    Nicknames  = 32,
    Roles      = 64,
    Lessons    = 128,
    Items      = 256,
    Counters   = 512,
    All        = 0x3FF,
}

public static class EditOps
{
    /// <summary>Longest player name the game accepts ("zXIJz*Modded*Sa"). Spaces are not allowed.</summary>
    public const int PlayerNameMax = 15;

    /// <summary>Applies the game's player-name rules: no spaces, at most 15 characters.</summary>
    public static string CleanPlayerName(string name)
    {
        var s = name.Replace(" ", "");
        return s.Length > PlayerNameMax ? s[..PlayerNameMax] : s;
    }

    /// <summary>Item kinds as stored in the item box, with the words shown for them.</summary>
    public static readonly (string type, string label, string prefix, string table)[] ItemKinds =
    {
        ("Jacket", "Top", "ID_CustomJacket_", "DT_CustomJacket"),
        ("Pants", "Bottom", "ID_CustomPants_", "DT_CustomPants"),
        ("Accessory", "Accessory", "ID_CustomAccessory_", "DT_CustomAccessories"),
        ("Facepaint", "Face paint", "ID_CustomFacePaint_", "DT_CustomFacePaint"),
        ("Weapon", "Weapon", "ID_Weapon_", "DT_WeaponData"),
        ("NinjaWeapon", "Ninja tool", "ID_CustomParts_", "DT_NinjaWeaponData"),
    };

    /// <summary>IDs the game uses as placeholders; never offered as items to add.</summary>
    public static bool IsPlaceholder(string id) =>
        id.EndsWith("_None", StringComparison.Ordinal) || id.EndsWith("_Never", StringComparison.Ordinal);

    /// <summary>Every item the game knows, for the item box drop-downs.</summary>
    public static List<NameEntry> AllItems(GameNames names) =>
        ItemKinds.SelectMany(k => names.Entries(k.table)).Where(e => !IsPlaceholder(e.Id)).ToList();

    /// <summary>
    /// Puts an item into the first empty item box slot. Clothes come with the skills the game
    /// gives them by default. Returns false when the box is full.
    /// </summary>
    public static bool PutItem(List<InventoryItem> items, GameNames names, string id)
    {
        var slot = items.FirstOrDefault(i => i.IsEmpty);
        if (slot == null) return false;
        var info = names.Info(id);
        slot.Clear();
        slot.Id = id;
        slot.Type = ItemKinds.FirstOrDefault(k => id.StartsWith(k.prefix, StringComparison.Ordinal)).type ?? "None";
        if (info != null && info.Skills.Length == 3 && info.Skills[0].StartsWith("ID_Skill_", StringComparison.Ordinal))
        {
            slot.Skill1 = info.Skills[0]; slot.Skill2 = info.Skills[1]; slot.Skill3 = info.Skills[2];
            slot.Flag = true;
        }
        return true;
    }

    /// <summary>DLC weapons and ninja tools (the item box kinds the tables mark as DLC).</summary>
    public static List<NameEntry> DlcItems(GameNames names) => AllItems(names).Where(e => names.IsDlc(e.Id)).ToList();

    public static int MasterSeason(string id)
    {
        string s = id.StartsWith("ID_Master_", StringComparison.Ordinal) ? id["ID_Master_".Length..] : id;
        if (s.StartsWith("Master_", StringComparison.Ordinal)) s = s["Master_".Length..];
        if (s.Length >= 2 && s[0] == 'D' && char.IsDigit(s[1]))
        {
            int end = 1;
            while (end < s.Length && char.IsDigit(s[end])) end++;
            if (int.TryParse(s.AsSpan(1, end - 1), out int n))
                return n < 10 ? n : n / 10;
        }
        if (s is "Jiraiya" or "Hiruzen" or "Orochimaru" or "Tobirama" or "Hashirama" or "Minato" or "Tsunade" or "Obito" or "Madara")
            return 1;
        return 0;
    }

    public static (int flagsSet, int itemsAdded, int countersSet) UnlockAll(
        GameNames names, GvasMap? flags, GvasMap? counters, List<InventoryItem>? items,
        UnlockCategory cats = UnlockCategory.All, HashSet<int>? seasons = null)
    {
        int flagsSet = 0, itemsAdded = 0, countersSet = 0;

        if (flags != null)
        {
            var existing = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < flags.Entries.Count; i++)
            {
                string key = Text(flags.Entries[i].Key);
                existing.Add(key);
                if (flags.Entries[i].Value is true) continue;
                if (!FlagMatchesCategory(key, cats, seasons)) continue;
                if (SetMapValue(flags, i, true)) flagsSet++;
            }
            foreach (var key in names.AllExpectedFlags())
            {
                if (existing.Contains(key)) continue;
                if (!FlagMatchesCategory(key, cats, seasons)) continue;
                flags.Entries.Add(new KeyValuePair<object?, object?>((object)key, (object)true));
                flagsSet++;
            }
        }

        if (items != null && cats.HasFlag(UnlockCategory.Items))
        {
            var wanted = cats == UnlockCategory.All ? AllItems(names)
                : AllItems(names).Where(e => ItemMatchesCategory(e.Id, cats)).ToList();
            foreach (var e in MissingItems(items, wanted))
            {
                if (!PutItem(items, names, e.Id)) break;
                itemsAdded++;
            }
        }

        if (counters != null && cats.HasFlag(UnlockCategory.Counters))
        {
            for (int i = 0; i < counters.Entries.Count; i++)
            {
                string key = Text(counters.Entries[i].Key);
                int cur = counters.Entries[i].Value is int v ? v : 0;
                if (key.StartsWith("ID_Counter_MasterRank_", StringComparison.Ordinal))
                {
                    var range = names.CounterRange(key);
                    int max = range?.max ?? 5;
                    if (cur < max && SetMapValue(counters, i, max)) countersSet++;
                }
                else if (key.StartsWith("ID_Counter_MasterPoint_", StringComparison.Ordinal))
                {
                    var range = names.CounterRange(key);
                    int max = range?.max ?? 999999;
                    if (cur < max && SetMapValue(counters, i, max)) countersSet++;
                }
            }
        }

        return (flagsSet, itemsAdded, countersSet);
    }

    static bool FlagMatchesCategory(string key, UnlockCategory cats, HashSet<int>? seasons)
    {
        if (cats == UnlockCategory.All && seasons == null) return
            key.StartsWith("ID_Flag_Acquisition_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_Open_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_Clear_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_DLC_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_BASIC_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_Advanced_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_Master_", StringComparison.Ordinal) ||
            key.StartsWith("ID_Flag_Gat_Reward_", StringComparison.Ordinal);

        string rest = key.StartsWith("ID_Flag_", StringComparison.Ordinal) ? key["ID_Flag_".Length..] : key;
        foreach (var (prefix, _) in new[] { ("Acquisition_", ""), ("Open_", ""), ("Clear_", "") })
            if (rest.StartsWith(prefix, StringComparison.Ordinal)) { rest = rest[prefix.Length..]; break; }

        if (rest.StartsWith("CustomJacket_", StringComparison.Ordinal) ||
            rest.StartsWith("CustomPants_", StringComparison.Ordinal) ||
            rest.StartsWith("CustomAccessory_", StringComparison.Ordinal) ||
            rest.StartsWith("CustomFacePaint_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Cosmetics);

        if (rest.StartsWith("CustomHair_", StringComparison.Ordinal) ||
            rest.StartsWith("CustomForehead_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Hair);

        if (rest.StartsWith("Weapon_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Weapons);

        if (rest.StartsWith("Nickname_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Nicknames);

        if (rest.StartsWith("Role_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Roles);

        if (rest.StartsWith("DLC_Master_", StringComparison.Ordinal))
        {
            if (!cats.HasFlag(UnlockCategory.DlcMasters)) return false;
            return seasons == null || seasons.Contains(MasterSeason(rest["DLC_".Length..]));
        }

        if (rest.StartsWith("Gat_Reward_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.DlcMasters);

        if (rest.StartsWith("Master_", StringComparison.Ordinal))
        {
            int s = MasterSeason(rest);
            if (s >= 1)
            {
                if (!cats.HasFlag(UnlockCategory.DlcMasters)) return false;
                return seasons == null || seasons.Contains(s);
            }
            return cats.HasFlag(UnlockCategory.Masters);
        }

        if (rest.StartsWith("BASIC_", StringComparison.Ordinal))
        {
            if (!cats.HasFlag(UnlockCategory.Lessons)) return false;
            int s = MasterSeason("ID_Master_" + rest["BASIC_".Length..].Split('_')[0]);
            if (s >= 1 && seasons != null) return seasons.Contains(s);
            return true;
        }

        if (rest.StartsWith("Advanced_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Lessons);

        if (rest.StartsWith("ML_", StringComparison.Ordinal) ||
            rest.StartsWith("Mission_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Masters);

        return false;
    }

    static bool ItemMatchesCategory(string id, UnlockCategory cats)
    {
        if (id.StartsWith("ID_CustomJacket_", StringComparison.Ordinal) ||
            id.StartsWith("ID_CustomPants_", StringComparison.Ordinal) ||
            id.StartsWith("ID_CustomAccessory_", StringComparison.Ordinal) ||
            id.StartsWith("ID_CustomFacePaint_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Cosmetics);
        if (id.StartsWith("ID_Weapon_", StringComparison.Ordinal) ||
            id.StartsWith("ID_CustomParts_", StringComparison.Ordinal))
            return cats.HasFlag(UnlockCategory.Weapons);
        return false;
    }

    /// <summary>Items of <paramref name="wanted"/> that the item box does not hold yet.</summary>
    public static List<NameEntry> MissingItems(List<InventoryItem> items, IEnumerable<NameEntry> wanted)
    {
        var owned = new HashSet<string>(items.Select(i => i.Id), StringComparer.Ordinal);
        return wanted.Where(e => !owned.Contains(e.Id) && !IsPlaceholder(e.Id)).ToList();
    }

    /// <summary>
    /// Changes the value of one map entry, keeping the original key object and, when the text
    /// is unchanged, the original string object so its null/UTF-16 form survives.
    /// Returns true when something changed.
    /// </summary>
    public static bool SetMapValue(GvasMap map, int index, object? value)
    {
        var e = map.Entries[index];
        if (value is string s)
        {
            if (Text(e.Value) == s) return false;
            if (s.Length == 0 && map.ValueType == "StrProperty") value = null; // the game stores empty strings as null
        }
        else if (Equals(value, e.Value)) return false;
        value ??= map.ValueType switch { "IntProperty" => 0, "BoolProperty" => false, _ => null };
        map.Entries[index] = new KeyValuePair<object?, object?>(e.Key, value);
        return true;
    }

    /// <summary>Text of a GVAS string value (string, wide string or null).</summary>
    public static string Text(object? v) => v switch
    {
        null => "",
        GvasWideString w => w.Value,
        _ => v.ToString() ?? "",
    };
}

/// <summary>
/// Reads and writes one field of a struct, creating it in the save the first time it is set
/// (native structs can be edited but are never created).
/// </summary>
public sealed class FieldSlot
{
    private readonly SaveSchema _schema;
    private readonly string? _structName;
    private readonly List<GvasProperty> _props;
    private GvasProperty? _prop;
    public readonly FieldDef Def;

    public FieldSlot(SaveSchema schema, string? structName, List<GvasProperty> props, string field)
    {
        _schema = schema;
        _structName = structName;
        _props = props;
        _prop = props.FirstOrDefault(p => p.Name == field);
        Def = schema.Fields(structName).FirstOrDefault(f => f.Name == field)
              ?? new FieldDef { Name = field, Type = _prop?.Type ?? "NameProperty", Detail = _prop?.EnumName ?? _prop?.StructName ?? "" };
    }

    public bool Stored => _prop != null;
    public object? Value => _prop?.Value;

    /// <summary>Sets the value. Returns true when the save changed.</summary>
    public bool Set(object? value)
    {
        if (value == null) return false;
        if (_prop == null)
        {
            if (Def.Type == "StructProperty") return false;
            _prop = SaveSchema.Create(Def);
            _schema.InsertInOrder(_structName, _props, _prop);
        }
        // Leave text alone unless it really changed, so its original encoding survives.
        else if (value is string s && s == EditOps.Text(_prop.Value)) return false;
        else if (Equals(value, _prop.Value)) return false;
        _prop.Value = value;
        return true;
    }
}
