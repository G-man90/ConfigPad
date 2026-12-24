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
        return s;
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, true);
    }
}
