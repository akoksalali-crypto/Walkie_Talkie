using System.Text.Json;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Manages persistent target groups stored in groups.json.
/// </summary>
public sealed class GroupManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _sync = new();
    private List<TargetGroup> _groups = new();

    public GroupManager(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "groups.json");
        Load();
    }

    public IReadOnlyList<TargetGroup> GetGroups()
    {
        lock (_sync)
        {
            return _groups
                .Select(g => new TargetGroup
                {
                    Id = g.Id,
                    Name = g.Name,
                    MemberDeviceIds = new List<Guid>(g.MemberDeviceIds)
                })
                .ToList();
        }
    }

    public TargetGroup CreateGroup(string name, IEnumerable<Guid> memberDeviceIds)
    {
        var cleanName = name.Trim();
        if (string.IsNullOrEmpty(cleanName))
            throw new ArgumentException("Grup adı boş olamaz.", nameof(name));

        var distinctIds = memberDeviceIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (distinctIds.Count == 0)
            throw new ArgumentException("Grup için en az bir cihaz seçilmelidir.", nameof(memberDeviceIds));

        lock (_sync)
        {
            var group = new TargetGroup
            {
                Id = Guid.NewGuid(),
                Name = cleanName,
                MemberDeviceIds = distinctIds
            };
            _groups.Add(group);
            SaveInternal();
            return new TargetGroup
            {
                Id = group.Id,
                Name = group.Name,
                MemberDeviceIds = new List<Guid>(group.MemberDeviceIds)
            };
        }
    }

    public bool DeleteGroup(Guid groupId)
    {
        lock (_sync)
        {
            var removed = _groups.RemoveAll(g => g.Id == groupId) > 0;
            if (removed)
                SaveInternal();
            return removed;
        }
    }

    public bool RenameGroup(Guid groupId, string newName)
    {
        var cleanName = newName.Trim();
        if (string.IsNullOrEmpty(cleanName))
            return false;

        lock (_sync)
        {
            var group = _groups.FirstOrDefault(g => g.Id == groupId);
            if (group is null)
                return false;
            group.Name = cleanName;
            SaveInternal();
            return true;
        }
    }

    private void Load()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    var json = File.ReadAllText(_filePath);
                    var loaded = JsonSerializer.Deserialize<List<TargetGroup>>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        _groups = loaded;
                        return;
                    }
                }
            }
            catch
            {
                // Ignore corrupted file and start fresh
            }

            _groups = new List<TargetGroup>();
        }
    }

    private void SaveInternal()
    {
        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(_groups, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
