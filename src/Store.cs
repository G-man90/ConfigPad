using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ConfigPad;

public sealed class Store
{
    public List<Profile> Profiles { get; set; } = [];
    public int Selected { get; set; }
    /// <summary>Null until chosen by hand; the look then follows the connected pad.</summary>
    public bool? PlayStationLook { get; set; }

    /// <summary>Which layout each known pad uses: pad key to index in <see cref="Profiles"/>.</summary>
    public Dictionary<string, int> Pads { get; set; } = [];

    [JsonIgnore] public Profile Current => Profiles[Selected];

    static readonly JsonSerializerOptions Json = new()
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Kept beside the app so moving the folder moves the mappings with it.</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "mappings.json");

    public static Store Load(string path)
    {
        Store? s = null;
        if (File.Exists(path))
        {
            try { s = JsonSerializer.Deserialize<Store>(File.ReadAllText(path), Json); }
            catch (JsonException) { File.Copy(path, path + ".broken", true); }
        }
        s ??= new Store();
        if (s.Profiles.Count == 0) s.Profiles.Add(new Profile());
        s.Selected = Math.Clamp(s.Selected, 0, s.Profiles.Count - 1);
        s.Pads ??= [];
        foreach (var (key, i) in s.Pads.ToList()) s.Pads[key] = Math.Clamp(i, 0, s.Profiles.Count - 1);
        return s;
    }

    /// <summary>Makes sure every connected pad has a layout. True when something was added.</summary>
    public bool Meet(IReadOnlyList<PadInfo> connected)
    {
        // Before pads had their own layouts, the selected one applied to whichever pad was used.
        bool first = Pads.Count == 0, changed = false;
        foreach (var p in connected.Where(p => !Pads.ContainsKey(p.Key)).ToList())
        {
            changed = true;
            // The same kind of pad, remembered but not connected now, was most likely moved to another port.
            var moved = first ? null : Pads.Keys.FirstOrDefault(k => Model(k) == Model(p.Key) && connected.All(c => c.Key != k));
            if (moved != null) { Pads[p.Key] = Pads[moved]; Pads.Remove(moved); }
            else if (first) Pads[p.Key] = Selected;
            else
            {
                var name = p.Name;
                for (int n = 2; Profiles.Any(x => x.Name == name); n++) name = $"{p.Name} {n}";
                Profiles.Add(new Profile { Name = name });
                Pads[p.Key] = Profiles.Count - 1;
            }
        }
        return changed;
    }

    static string Model(string key) => key.Split('\\') is [_, var model, ..] ? model : key;

    /// <summary>Pads that used the selected layout move to the one before it.</summary>
    public void DeleteSelected()
    {
        int gone = Selected;
        Profiles.RemoveAt(gone);
        Selected = Math.Max(0, gone - 1);
        foreach (var (key, i) in Pads.ToList())
            if (i == gone) Pads[key] = Selected; else if (i > gone) Pads[key] = i - 1;
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, true);
    }
}
