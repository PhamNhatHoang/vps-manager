using System;
using System.Text.Json.Serialization;

namespace VPSManager.Models;

/// <summary>Một dòng trong "Hoạt động gần đây".</summary>
public record ActivityItem(DateTime Time, string Title, string Category, bool IsSuccess)
{
    [JsonIgnore]
    public string TimeText => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("dd/MM");
}
