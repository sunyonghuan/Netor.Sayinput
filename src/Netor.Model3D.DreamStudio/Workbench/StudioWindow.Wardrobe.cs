using Avalonia.Controls;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.WardrobeThumbnail;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private Character Dressed => _trial ?? Actor;
    private string? _trialId;

    private void WardrobePage()
    {
        Add(Label("左右以角色自身为准。选中单件可再次点击卸下。"));
        switch (_tab)
        {
            case 3:
                Slot("衣身", "upper.body");
                Slot("披肩", "shoulder.cape");
                Pair("袖", "arm.sleeve");
                break;
            case 4:
                Slot("裙裤", "lower.body");
                Slot("腰封", "waist.belt");
                break;
            case 5: Pair("发钗", "head.pin"); break;
            case 6:
                Slot("项链", "neck.jewel");
                Pair("耳坠", "face.ear");
                Pair("手镯", "hand.wrist");
                Pair("手持", "hand.held");
                break;
            case 7:
                Pair("鞋", "shoe", true);
                Pair("袜", "sock", true);
                break;
        }
    }

    private void Pair(string title, string slot, bool both = false)
    {
        Slot("左" + title, slot + ".L");
        Slot("右" + title, slot + ".R");
        if (!both) return;
        var rows = new List<WardrobeRow>();
        foreach (var left in Pack.Parts.Where(p => p.Slots.Contains(slot + ".L")))
        {
            var right = Pack.Parts.FirstOrDefault(p => p.Slots.Contains(slot + ".R") && p.Shape == left.Shape && p.Color == left.Color);
            if (right is null) continue;
            bool on = Dressed.Wear.Contains(left.Id) && Dressed.Wear.Contains(right.Id);
            rows.Add(new([left, right], NameOf(left), $"双{title} · 左右成对", on, on ? "已穿戴" : "成对换上",
                () => { if (!on) Equip([left.Id, right.Id], $"双{title} · {NameOf(left)}"); }));
        }
        if (rows.Count > 0) Add(WardrobeRow.List("成对换" + title, rows));
    }

    private void Slot(string title, string key)
    {
        var equipped = Wardrobe.Bind(Pack.Parts, Dressed.Wear).GetValueOrDefault(key);
        var rows = new List<WardrobeRow>();
        foreach (var part in Pack.Parts.Where(p => p.Slots.Contains(key)))
        {
            string name = NameOf(part);
            string detail = part.Shape == "dress" ? "同时占用上装和下装" : title;
            bool current = part == equipped;
            string state = current ? (_trial is null ? "已穿戴" : "试穿中") + " · 卸下" : "穿戴";
            rows.Add(new([part], name, detail, current, state, () =>
            {
                if (current) Equip([], $"{title} · {name}", key);
                else Equip([part.Id], $"{title} · {name}");
            }));
        }
        if (rows.Count == 0)
        {
            Add(Label($"当前包没有{title}。可重载包含此类部件的工作包。"));
            return;
        }
        Add(Label(title + (equipped is null ? " · 未穿戴" : " · " + NameOf(equipped)), 14, true),
            WardrobeRow.List(title, rows));
    }

    private async void Equip(string[] additions, string description, string? remove = null)
    {
        var selected = Wardrobe.Bind(Pack.Parts, additions);
        var dress = Wardrobe.Bind(Pack.Parts, Dressed.Wear).GetValueOrDefault("upper.body");
        if (dress?.Shape == "dress" && (remove is "upper.body" or "lower.body" ||
            selected.ContainsKey("upper.body") != selected.ContainsKey("lower.body")))
        {
            if (await Ask("将卸下整件连衣裙，未另选的上装或下装会留空。", "继续") != 1) return;
        }
        string feedback = (remove is null ? "已穿戴：" : "已卸下：") + description;
        if (_trial is not null)
        {
            _trial = _trial with { Wear = Wardrobe.Replace(Pack.Parts, _trial.Wear, additions, remove) };
            _trialId = null;
            _trialName.Text = "试穿 · 自选搭配";
            Notice("仅预览 · " + feedback);
            Refresh();
            return;
        }
        Change(() => _editor.Wear(additions, remove), feedback: feedback);
    }

    private void SwapLeft()
    {
        const string key = "arm.sleeve.L";
        var choices = Pack.Parts.Where(p => p.Slots.Contains(key)).ToArray();
        if (choices.Length == 0) { Notice("当前包没有可用左袖", true); return; }
        int current = Array.FindIndex(choices, p => Dressed.Wear.Contains(p.Id));
        if (choices.Length == 1 && current == 0) Equip([], "左袖", key);
        else
        {
            var next = choices[(current + 1) % choices.Length];
            Equip([next.Id], "左袖 · " + NameOf(next));
        }
    }

    private void RestoreMannequin()
    {
        // 试穿不进历史；已是素模时不制造无变化的撤销记录。
        Change(() =>
        {
            if (Actor.Wear.Length > 0) _editor.EditActor(Actor with { Wear = [] });
        }, feedback: "已恢复素模，穿戴与试穿均已清空");
    }

    private void OutfitPage()
    {
        Add(Label("点击套装试穿，保留未占用部位的搭配。确认后才会保存到角色。"));
        var rows = new List<WardrobeRow>();
        foreach (var outfit in Pack.Outfits)
        {
            string title = outfit.Name ?? "套装 · " + outfit.Id;
            var parts = Wardrobe.Bind(Pack.Parts, outfit.Wear).Values.Distinct().ToArray();
            bool active = _trial is not null && _trialId == outfit.Id;
            bool on = parts.Length == 0 ? Actor.Wear.Length == 0 : outfit.Wear.All(Actor.Wear.Contains);
            string detail = parts.Length == 0 ? "素模 · 清空穿戴" : $"{parts.Length} 件 · {string.Join("、", parts.Select(NameOf))}";
            rows.Add(new(parts, title, detail, active || on, active ? "试穿中" : on ? "已穿戴" : "试穿", () =>
            {
                _trial = Actor with { Wear = parts.Length == 0 ? [] : Wardrobe.Replace(Pack.Parts, Actor.Wear, outfit.Wear) };
                _trialId = outfit.Id;
                _trialName.Text = "试穿 · " + title;
                Notice("正在试穿，保存工作包不包含预览");
                Refresh();
            }));
        }
        Add(rows.Count > 0 ? WardrobeRow.List("套装试穿", rows) : Label("没有套装。搭配后可另存为套装。"));
        var name = Field("新套装名称", "");
        var create = ActionButton("另存为套装", () => Change(() =>
        {
            string id = name.Text?.Trim() ?? "";
            PackageRules.Require(id.Length > 0 && !Pack.Outfits.Any(o => o.Id == id), "套装名称不能为空或重复");
            _editor.Edit(Pack with { Outfits = [.. Pack.Outfits, new Outfit(id, Actor.Wear, id)] });
        }, feedback: "已添加套装，保存工作包后生效"));
        create.IsEnabled = _trial is null;
        Add(Label("保存当前已确认的搭配", 14, true), Columns("*,Auto", name, create));
    }

    private void ConfirmTrial()
    {
        if (_trial is not { } trial) return;
        Change(() =>
        {
            if (!Actor.Wear.ToHashSet().SetEquals(trial.Wear)) _editor.EditActor(trial);
        }, feedback: "已确认穿戴");
    }

    private void CancelTrial()
    {
        _trial = null;
        Notice("已取消试穿，恢复原搭配");
        Refresh();
    }
}
