using System.Text.Json;

namespace QQFO.P81;

internal static class Feedback
{
    internal static string Describe(AbilityResult outcome)
    {
        var data = JsonSerializer.SerializeToElement(outcome.Data, Adapter.Json);
        var result = Field(data, "result");
        if (result.ValueKind == JsonValueKind.Undefined) result = data;
        var status = outcome.Status switch
        {
            "no_match" => "没有测到符合条件的结果",
            "no_target" => "当前没有目标",
            "target_not_found" => "当前目标未在场景中找到",
            "target_retired" => "当前目标已退役",
            "creature_identity_unconfirmed" => "没有测到已确认的怪物，场景中有身份待确认的生物",
            "controller_window_mismatch" => $"选中人物的窗口与 MAA 当前窗口不一致（选中 HWND {Value(data, "selectedHwnd")}，当前 HWND {Value(data, "controllerHwnd")}）。请在 MAA 切换到对应窗口",
            "character_occupied" => $"人物已被占用，配置 {Value(data, "configuration") ?? Value(data, "bindingConfiguration") ?? "见选择窗"}",
            "keyword_no_match" => "没有人物名称匹配该关键字",
            "unbound" => "当前未绑定人物，请先运行初始化",
            "binding_reused" => "已复用当前绑定",
            "bound" => "已绑定人物",
            "binding_valid" => "角色与窗口绑定有效",
            "selected" => "已选中人物",
            "cancelled" => "已取消选择",
            "queue_empty" => "命令队列为空",
            "map_loading" or "scene_changed" => "地图正在加载或切换，请在稳定后重新查询",
            "grid_reachable" => "客户端网格可达",
            "grid_unreachable" => "客户端网格不可达",
            "ready" => "角色已就绪",
            "matched" or "queried" or "target_found" or "discovered" or "scanned" => "查询完成",
            _ => $"{(outcome.Success ? "完成" : "未完成")}（{outcome.Status}）"
        };

        List<string> parts = [status];
        if (Value(result, "resourceKey") is { } key)
            parts.Add($"地图 {Value(result, "name") ?? ""}，资源键 {key}，资源值 {Value(result, "resource")}");
        if (Value(result, "count") is { } count) parts.Add($"数量 {count}");
        if (Value(result, "attribute") is { } attribute) parts.Add($"{attribute} = {Value(result, "actual")}");
        if (Point(result, "world") is { } world) parts.Add($"世界坐标 {world}，界面坐标 {Point(result, "display")}");
        if (Value(result, "raw") is { } raw) parts.Add($"动作原值 {raw}");
        var attributes = Field(result, "raw");
        if (Value(attributes, "hp") is { } hp)
            parts.Add($"HP {hp}/{Value(attributes, "max_hp")}，MP {Value(attributes, "mp")}/{Value(attributes, "max_mp")}，等级 {Value(attributes, "level")}");
        if (Field(result, "moving").ValueKind != JsonValueKind.Undefined)
            parts.Add(Field(result, "moving").ValueKind switch { JsonValueKind.True => "正在移动", JsonValueKind.False => "未观测到移动", _ => "移动状态待确认" });
        if (Value(Field(result, "target"), "name") is { } target) parts.Add($"目标 {target}");
        if (Value(data, "sceneGeneration") is { } scene) parts.Add($"场景代次 {scene}");
        return string.Join("；", parts).Replace('\n', ' ').Replace('\r', ' ');
    }

    private static JsonElement Field(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(name, out var field) ? field : default;

    private static string? Value(JsonElement value, string name)
    {
        var field = Field(value, name);
        return field.ValueKind is JsonValueKind.String or JsonValueKind.Number ? field.ToString() : null;
    }

    private static string? Point(JsonElement value, string name)
    {
        var point = Field(value, name);
        return Value(point, "x") is { } x && Value(point, "y") is { } y ? $"({x}, {y})" : null;
    }
}
