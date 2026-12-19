namespace Netor.Model3D.DreamStudio.Model;

internal static class Wardrobe
{
    // 生成器支持的精确占位。左右以角色坐标为准，绝不从部件 ID 推测。
    public static bool Supports(Part part) => (part.Shape, part.Slots) switch
    {
        ("buns" or "longHair", ["head.hair"]) => true,
        ("camellia" or "jadePin", ["head.pin.L" or "head.pin.R"]) => true,
        ("earring", ["face.ear.L" or "face.ear.R"]) => true,
        ("pendant", ["neck.jewel"]) => true,
        ("cape", ["shoulder.cape"]) => true,
        ("sleeve", ["arm.sleeve.L" or "arm.sleeve.R"]) => true,
        ("bangle", ["hand.wrist.L" or "hand.wrist.R"]) => true,
        ("fan", ["hand.held.L" or "hand.held.R"]) => true,
        ("bodice", ["upper.body"]) => true,
        ("belt", ["waist.belt"]) => true,
        ("pleatedSkirt" or "shortSkirt" or "trousers", ["lower.body"]) => true,
        ("dress", ["upper.body", "lower.body"] or ["lower.body", "upper.body"]) => true,
        ("sock" or "stocking", ["sock.L" or "sock.R"]) => true,
        ("slipper" or "boot", ["shoe.L" or "shoe.R"]) => true,
        _ => false
    };

    public static Dictionary<string, Part> Bind(Part[] parts, string[] wear, string field = "wear")
    {
        var slots = new Dictionary<string, Part>();
        for (int i = 0; i < wear.Length; i++)
        {
            var part = Array.Find(parts, item => item.Id == wear[i])
                ?? throw new InvalidDataException($"{field}[{i}]: {wear[i]} ?");
            foreach (string slot in part.Slots)
                if (!slots.TryAdd(slot, part))
                    throw new InvalidDataException($"{field}[{i}]: {part.Id} / {slots[slot].Id} ({slot})");
        }
        return slots;
    }

    public static string[] Replace(Part[] parts, string[] wear, string[] additions, string? remove = null)
    {
        var occupied = Bind(parts, additions);
        var keep = Bind(parts, wear).Values.Distinct()
            .Where(p => !p.Slots.Any(s => s == remove || occupied.ContainsKey(s)))
            .Select(p => p.Id);
        return [.. keep, .. additions];
    }
}
