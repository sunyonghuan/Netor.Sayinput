// 来源：官方 Qwen-Audio-TTS 音色列表页与 Qwen-Audio-Realtime 指南「音色配置」节（2026-12-09 核实）。
namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 千问 realtime 静态目录：模型与音色清单（不联网）。
/// 3.1 系列音色 89 项（longanqian_v3.1 默认 + 88 项 TTS 清单）；3.0 系列音色 5 项。
/// </summary>
internal static class QwenCatalog
{
    /// <summary>目录核实日期（官方资料核实于 2026-12-09）。</summary>
    public const string CatalogDate = "2026-12-09";

    /// <summary>realtime 模型目录（4 项，3.1-plus 推荐第一）。</summary>
    internal static readonly (string Value, string Label)[] Models =
    [
        ("qwen-audio-3.1-realtime-plus", "qwen-audio-3.1-realtime-plus（推荐）"),
        ("qwen-audio-3.1-realtime-flash", "qwen-audio-3.1-realtime-flash"),
        ("qwen-audio-3.0-realtime-plus", "qwen-audio-3.0-realtime-plus"),
        ("qwen-audio-3.0-realtime-flash", "qwen-audio-3.0-realtime-flash"),
    ];

    /// <summary>3.1 系列音色目录（89 项，longanqian_v3.1 默认第一）。</summary>
    internal static readonly (string Value, string Label)[] Voices31 =
    [
        ("longanqian_v3.1", "龙安倩（默认）"),
        ("longanlingxin_v3.1", "龙安灵心"),
        ("xunanchuan_v3.1", "许南川"),
        ("longanhuan_v3.1", "龙安欢"),
        ("longanfengyue_v3.1", "龙安风悦"),
        ("yuxiaoyun_v3.1", "于小云"),
        ("qiaoxiaojiao_v3.1", "乔小娇"),
        ("xiaxiaochen_v3.1", "夏小晨"),
        ("anmingyuan_v3.1", "安明远"),
        ("wenhuaiqing_v3.1", "温怀清"),
        ("anxiaolan_v3.1", "安小岚"),
        ("xieshurou_v3.1", "谢舒柔"),
        ("baiqinglan_v3.1", "白清岚"),
        ("xuyuyuan_v3.1", "许玉远"),
        ("anruorou_v3.1", "安若柔"),
        ("wenhuaizhi_v3.1", "闻怀之"),
        ("xiaoxingzhi_v3.1", "萧行之"),
        ("guyunshu_v3.1", "顾云舒"),
        ("huozhuoshi_v3.1", "霍拙石"),
        ("yeqinghe_v3.1", "叶清禾"),
        ("yunhuanhuan_v3.1", "云欢欢"),
        ("xuxiaoqiao_v3.1", "徐小俏"),
        ("baianran_v3.1", "白安然"),
        ("xuyanchu_v3.1", "许言初"),
        ("yezhiqing_v3.1", "叶知晴"),
        ("andi_v3.1", "安迪"),
        ("anyuqing_v3.1", "安语晴"),
        ("linxiaoling_v3.1", "林小灵"),
        ("longfeifei_v3.1", "龙菲菲"),
        ("longjing_v3.1", "龙婧"),
        ("longqiang_v3.1", "龙嫱"),
        ("longyan_v3.1", "龙颜"),
        ("longxiaobai_v3.1", "龙小白"),
        ("longyue_v3.1", "龙悦"),
        ("longcheng_v3.1", "龙橙"),
        ("longlaotie_v3.1", "龙老铁"),
        ("longshao_v3.1", "龙邵"),
        ("longshu_v3.1", "龙书"),
        ("longze_v3.1", "龙泽"),
        ("longhao_v3.1", "龙浩"),
        ("longjin_v3.1", "龙津"),
        ("longnan_v3.1", "龙楠"),
        ("longshuo_v3.1", "龙硕"),
        ("longtian_v3.1", "龙天"),
        ("longxiaocheng_v3.1", "龙小诚"),
        ("longke_v3.1", "龙可"),
        ("loongbella_v3.1", "Bella"),
        ("Emily_v3.1", "Emily"),
        ("Luna_v3.1", "Luna"),
        ("Eric_v3.1", "Eric"),
        ("Luca_v3.1", "Luca"),
        ("Abby_v3.1", "Abby"),
        ("Annie_v3.1", "Annie"),
        ("Ava_v3.1", "Ava"),
        ("Beth_v3.1", "Beth"),
        ("Betty_v3.1", "Betty"),
        ("Cally_v3.1", "Cally"),
        ("Cindy_v3.1", "Cindy"),
        ("Donna_v3.1", "Donna"),
        ("Andy_v3.1", "Andy"),
        ("Brian_v3.1", "Brian"),
        ("David_v3.1", "David"),
        ("longanyuanfei_v3.1", "龙安元妃"),
        ("longjielidou_v3.1", "龙杰力豆"),
        ("longanlingxi_v3.1", "龙安灵希"),
        ("longhuohuo_v3.1", "龙火火"),
        ("longyingtao_v3.1", "龙应桃"),
        ("longanya_v3.1", "龙安雅"),
        ("longwan_v3.1", "龙婉"),
        ("longxing_v3.1", "龙星"),
        ("longhua_v3.1", "龙华"),
        ("longhan_v3.1", "龙寒"),
        ("longanzhi_v3.1", "龙安智"),
        ("longzhe_v3.1", "龙哲"),
        ("longanyang_v3.1", "龙安洋"),
        ("libai_v3.1", "李白"),
        ("longling_v3.1", "龙铃"),
        ("longniuniu_v3.1", "龙牛牛"),
        ("longshanshan_v3.1", "龙闪闪"),
        ("longpaopao_v3.1", "龙泡泡"),
        ("loongstella_v3.1", "Stella"),
        ("longyuan_v3.1", "龙媛"),
        ("longmiao_v3.1", "龙妙"),
        ("longsanshu_v3.1", "龙三叔"),
        ("longanli_v3.1", "龙安莉"),
        ("longanwen_v3.1", "龙安温"),
        ("longanlang_v3.1", "龙安朗"),
        ("longxiaoxia_v3.1", "龙小夏"),
        ("longanchong_v3.1", "龙安冲"),
    ];

    /// <summary>3.0 系列音色目录（5 项，longanqian 默认第一）。</summary>
    internal static readonly (string Value, string Label)[] Voices30 =
    [
        ("longanqian", "龙安倩（默认）"),
        ("longanlingxin", "龙安灵心"),
        ("longanlingxi", "龙安灵希"),
        ("longanxiaoxin", "龙安小新"),
        ("longanlufeng", "龙安陆峰"),
    ];

    /// <summary>
    /// 按模型选择音色目录：model 以 "qwen-audio-3.0" 开头（忽略大小写）返回 3.0 目录（5 项），
    /// 其余（含 null / 未知模型）返回 3.1 目录（89 项）。
    /// </summary>
    /// <param name="model">模型 ID，可为 null。</param>
    /// <returns>对应系列的音色目录数组。</returns>
    public static (string Value, string Label)[] GetVoices(string? model)
    {
        return model is not null && model.StartsWith("qwen-audio-3.0", StringComparison.OrdinalIgnoreCase)
            ? Voices30
            : Voices31;
    }

    /// <summary>
    /// 判断音色 ID 是否在指定模型的音色目录中（按 Value 忽略大小写精确匹配）。
    /// </summary>
    /// <param name="model">模型 ID，可为 null（按 3.1 目录校验）。</param>
    /// <param name="voiceId">待校验的音色 ID。</param>
    /// <returns>命中目录返回 true，否则 false。</returns>
    public static bool ContainsVoice(string? model, string voiceId)
    {
        foreach (var (value, _) in GetVoices(model))
        {
            if (string.Equals(value, voiceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}