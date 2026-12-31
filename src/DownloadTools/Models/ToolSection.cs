using System;
using System.Collections.Generic;
using System.Linq;

namespace DownloadTools.Models;

/// <summary>
/// Một dòng trong menu bên trái, dựng hoàn toàn từ trường "Category" của tools.json.
/// "Nhóm / Mục" tạo mục con nằm dưới tiêu đề nhóm; "Mục" tạo mục đứng riêng.
/// </summary>
public class ToolSection
{
    private const string UncategorizedTitle = "Khác";
    private const string AllToolsTitle = "Tất cả công cụ";

    public required string Title { get; init; }
    public required bool IsChild { get; init; }
    public required IReadOnlyList<ToolDownloadItem> Tools { get; init; }

    /// <summary>Nhóm không chứa trực tiếp tool nào thì chỉ là tiêu đề, không bấm được.</summary>
    public bool IsSelectable => Tools.Count > 0;
    public bool IsHeader => !IsSelectable;
    public bool IsTopLevel => !IsChild;

    /// <summary>Dùng để giữ mục đang chọn khi tải lại danh sách.</summary>
    public required string Key { get; init; }

    /// <summary>Thứ tự nhóm và mục theo thứ tự xuất hiện của tool trong tools.json.</summary>
    public static IReadOnlyList<ToolSection> Build(IReadOnlyList<ToolDownloadItem> tools)
    {
        var parsed = tools.Select(tool => (Tool: tool, Path: ParseCategory(tool.Category))).ToList();

        // File chưa phân loại tool nào thì một mục chung là đủ
        string fallback = parsed.All(p => p.Path == null) ? AllToolsTitle : UncategorizedTitle;

        var sections = new List<ToolSection>();
        var groups = parsed
            .OrderBy(p => p.Path == null) // Tool chưa phân loại xuống cuối; OrderBy giữ nguyên thứ tự còn lại
            .Select(p => (p.Tool, Group: p.Path?.Group ?? fallback, Child: p.Path?.Child))
            .GroupBy(p => p.Group, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            sections.Add(new ToolSection
            {
                Title = group.Key,
                Key = group.Key.ToLowerInvariant(),
                IsChild = false,
                Tools = group.Where(p => p.Child == null).Select(p => p.Tool).ToList()
            });

            foreach (var child in group.Where(p => p.Child != null).GroupBy(p => p.Child!, StringComparer.OrdinalIgnoreCase))
            {
                sections.Add(new ToolSection
                {
                    Title = child.Key,
                    Key = $"{group.Key}/{child.Key}".ToLowerInvariant(),
                    IsChild = true,
                    Tools = child.Select(p => p.Tool).ToList()
                });
            }
        }

        return sections;
    }

    private static (string Group, string? Child)? ParseCategory(string? category)
    {
        var parts = (category ?? string.Empty).Split('/', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => null,
            1 => (parts[0], null),
            _ => (parts[0], parts[1])
        };
    }
}
