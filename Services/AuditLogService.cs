using DRIVR.Models;

namespace DRIVR.Services;

public sealed class AuditLogService
{
    private readonly object _lock = new();
    private readonly List<AuditLogEntry> _entries = new();

    public void Add(string tag, string message, string? command = null)
    {
        lock (_lock)
        {
            _entries.Insert(0, new AuditLogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                Tag = tag,
                Message = message,
                Command = command
            });

            if (_entries.Count > 120)
            {
                _entries.RemoveRange(120, _entries.Count - 120);
            }
        }
    }

    public List<AuditLogEntry> GetAll()
    {
        lock (_lock)
        {
            return _entries.ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }
}
