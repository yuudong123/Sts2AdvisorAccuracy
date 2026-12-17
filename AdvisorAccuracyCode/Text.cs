using MegaCrit.Sts2.Core.Localization;

namespace AdvisorAccuracyCode;

/// <summary>The few strings this mod shows, in the languages the game ships.</summary>
internal static class Text
{
    private static readonly Dictionary<string, Dictionary<string, string>> Table = new()
    {
        ["eng"] = new()
        {
            ["title"] = "Advisor Match",
            ["without_shops"] = "Without shops {0}",
            ["with_shops"] = "With shops {0}",
            ["moves"] = "{0} moves",
            ["explain"] = "How often your choices outside combat match the advisor ({0}).\nYour pick's % divided by the top pick's (top pick = 100%, a near tie ≈ 100%). Identical options count as one. A shop visit counts as one move.",
            ["switch"] = "Click the title to switch advisor.",
            ["Map"] = "Map",
            ["CardReward"] = "Card rewards",
            ["Event"] = "Events",
            ["Rest"] = "Rest sites",
            ["CardSelect"] = "Card choices",
            ["Bundle"] = "Card packs",
            ["Crystal"] = "Crystal Sphere",
            ["Potion"] = "Potions",
            ["Shop"] = "Shops",
            ["ShopCardSelect"] = "Shop card choices",
        },
        ["kor"] = new()
        {
            ["title"] = "수 일치도",
            ["without_shops"] = "상점 제외 {0}",
            ["with_shops"] = "상점 포함 {0}",
            ["moves"] = "{0}수",
            ["explain"] = "전투 밖 선택이 어드바이저({0}) 추천과 얼마나 맞는지입니다.\n고른 선택지 확률을 최선수 확률로 나눈 값입니다(최선수 100%, 거의 같은 확률이면 거의 100%). 똑같은 선택지는 하나로 봅니다. 상점 방문 한 번은 한 수로 칩니다.",
            ["switch"] = "제목을 누르면 다른 어드바이저로 바뀝니다.",
            ["Map"] = "지도",
            ["CardReward"] = "카드 보상",
            ["Event"] = "이벤트",
            ["Rest"] = "휴식 장소",
            ["CardSelect"] = "카드 선택",
            ["Bundle"] = "카드 묶음",
            ["Crystal"] = "수정 구슬",
            ["Potion"] = "포션",
            ["Shop"] = "상점",
            ["ShopCardSelect"] = "상점 카드 선택",
        },
        ["jpn"] = new()
        {
            ["title"] = "一致率",
            ["without_shops"] = "ショップ除外 {0}",
            ["with_shops"] = "ショップ込み {0}",
            ["moves"] = "{0}手",
            ["explain"] = "戦闘外の選択がアドバイザー（{0}）の推奨とどれだけ一致するかを示します。\n選んだ選択肢の確率を最善手の確率で割った値です（最善手は100%）。同じ選択肢は1つと数えます。ショップ1回は1手と数えます。",
            ["switch"] = "タイトルをクリックするとアドバイザーを切り替えます。",
            ["Map"] = "マップ",
            ["CardReward"] = "カード報酬",
            ["Event"] = "イベント",
            ["Rest"] = "休憩所",
            ["CardSelect"] = "カード選択",
            ["Bundle"] = "カードパック",
            ["Crystal"] = "水晶玉",
            ["Potion"] = "ポーション",
            ["Shop"] = "ショップ",
            ["ShopCardSelect"] = "ショップのカード選択",
        },
        ["zhs"] = new()
        {
            ["title"] = "一致率",
            ["without_shops"] = "不含商店 {0}",
            ["with_shops"] = "含商店 {0}",
            ["moves"] = "{0}步",
            ["explain"] = "战斗外的选择与顾问（{0}）推荐的一致程度。\n所选项概率除以最佳选择概率（最佳选择为100%）。相同选项合并计算。每次进商店记为一步。",
            ["switch"] = "点击标题切换顾问。",
            ["Map"] = "地图",
            ["CardReward"] = "卡牌奖励",
            ["Event"] = "事件",
            ["Rest"] = "休息处",
            ["CardSelect"] = "卡牌选择",
            ["Bundle"] = "卡包",
            ["Crystal"] = "水晶球",
            ["Potion"] = "药水",
            ["Shop"] = "商店",
            ["ShopCardSelect"] = "商店卡牌选择",
        },
        ["zht"] = new()
        {
            ["title"] = "一致率",
            ["without_shops"] = "不含商店 {0}",
            ["with_shops"] = "含商店 {0}",
            ["moves"] = "{0}步",
            ["explain"] = "戰鬥外的選擇與顧問（{0}）推薦的一致程度。\n所選項機率除以最佳選擇機率（最佳選擇為100%）。相同選項合併計算。每次進商店記為一步。",
            ["switch"] = "點擊標題切換顧問。",
            ["Map"] = "地圖",
            ["CardReward"] = "卡牌獎勵",
            ["Event"] = "事件",
            ["Rest"] = "休息處",
            ["CardSelect"] = "卡牌選擇",
            ["Bundle"] = "卡包",
            ["Crystal"] = "水晶球",
            ["Potion"] = "藥水",
            ["Shop"] = "商店",
            ["ShopCardSelect"] = "商店卡牌選擇",
        },
    };

    public static string Title => Get("title");

    public static string WithoutShops => Get("without_shops");

    public static string WithShops => Get("with_shops");

    public static string Moves => Get("moves");

    public static string Explain => Get("explain");

    public static string Switch => Get("switch");

    public static string Kind(string kind) => Get(kind);

    private static string Get(string key)
    {
        string lang = LocManager.Instance?.Language ?? "eng";
        if (Table.TryGetValue(lang, out Dictionary<string, string>? t) && t.TryGetValue(key, out string? s))
        {
            return s;
        }

        return Table["eng"].TryGetValue(key, out string? e) ? e : key;
    }
}
