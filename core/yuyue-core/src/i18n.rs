//! The few words the core says to people itself (errors, the 常用规则, a chapter's 读/听 line),
//! in the interface's language. The apps set it once at launch from the system's.

use std::sync::atomic::{AtomicU8, Ordering};

const EN: u8 = 0;
const HANS: u8 = 1;
const HANT: u8 = 2;

static UI: AtomicU8 = AtomicU8::new(HANS);

/// "en…" is English; "zh-Hant" / "zh-TW" / "zh-HK" / "zh-MO" is Traditional Chinese;
/// any other "zh…" stays Simplified.
#[uniffi::export]
pub fn set_ui_language(language: String) {
    UI.store(parse_ui_language(&language), Ordering::Relaxed);
}

fn parse_ui_language(language: &str) -> u8 {
    let l = language.to_ascii_lowercase().replace('_', "-");
    if l.starts_with("zh") {
        if is_traditional_tag(&l) { HANT } else { HANS }
    } else {
        EN
    }
}

fn is_traditional_tag(l: &str) -> bool {
    let parts: Vec<&str> = l.split('-').collect();
    if parts.iter().any(|&p| p == "hans") {
        return false;
    }
    parts.iter().any(|&p| matches!(p, "hant" | "tw" | "hk" | "mo"))
}

pub fn english() -> bool {
    UI.load(Ordering::Relaxed) == EN
}

pub fn traditional() -> bool {
    UI.load(Ordering::Relaxed) == HANT
}

/// Convert Simplified Chinese UI text to clean modern Taiwan 繁體中文.
/// Uses MediaWiki + OpenCC ZhHant tables, normalizes archaic OpenCC glyphs
/// (e.g. 爲→為, 啓→啟, 羣→群, 纔→才, 裏→裡, 覈→核, 着→著, 臺→台), and applies
/// Taiwan Traditional UI terminology for core messages and fallback conversion.
pub fn zh_to_hant(text: &str) -> String {
    let raw = zhconv::zhconv(text, zhconv::Variant::ZhHant);
    let mut out = String::with_capacity(raw.len());
    for ch in raw.chars() {
        out.push(match ch {
            '爲' => '為',
            '啓' => '啟',
            '羣' => '群',
            '纔' => '才',
            '裏' => '裡',
            '覈' => '核',
            '僞' => '偽',
            '峯' => '峰',
            '衆' => '眾',
            '祕' => '秘',
            '牀' => '床',
            '脣' => '唇',
            '鉢' => '缽',
            '喫' => '吃',
            '着' => '著',
            '臺' => '台',
            _ => ch,
        });
    }
    if out.contains('里') {
        out = convert_locative_li(&out);
    }
    for (bad, good) in [
        ("箇中英", "個中英"),
        ("最多隻能", "最多只能"),
        ("清晰剋制", "清晰克制"),
        ("几乎", "幾乎"),
        (" 天后", " 天後"),
        ("天后過", "天後過"),
        ("天后再", "天後再"),
        ("填准", "填準"),
        ("不准", "不準"),
        ("才准", "才準"),
        ("占你", "佔你"),
        ("占 %", "佔 %"),
        ("占的", "佔的"),
        ("占記", "佔記"),
        ("占空", "佔空"),
        ("復制", "複製"),
        ("熒光", "螢光"),
        ("划過", "劃過"),
        ("行距松", "行距鬆"),
        ("或松的", "或鬆的"),
        // Taiwan Traditional UI terminology
        ("正則表達式", "正規表示式"),
        ("文件夾", "資料夾"),
        ("源文件", "原始檔案"),
        ("原文件", "原始檔案"),
        ("這個文件", "這個檔案"),
        ("該文件", "該檔案"),
        ("圖片文件", "圖片檔案"),
        ("快照文件", "快照檔案"),
        ("書文件", "書籍檔案"),
        ("詞典文件", "詞典檔案"),
        ("字幕文件", "字幕檔案"),
        ("音頻文件", "音訊檔案"),
        ("不可訪問", "無法存取"),
        ("重新添加", "重新加入"),
        ("導入", "匯入"),
        ("導出", "匯出"),
        ("查找", "尋找"),
        ("設置", "設定"),
        ("默認", "預設"),
        ("緩存", "快取"),
        ("局域網絡", "區域網路"),
        ("局域網路", "區域網路"),
        ("局域網", "區域網路"),
        ("移動網絡", "行動網路"),
        ("移動網路", "行動網路"),
        ("網絡", "網路"),
        ("內存", "記憶體"),
        ("屏幕", "螢幕"),
        ("全屏", "全螢幕"),
        ("軟件", "軟體"),
        ("設備", "裝置"),
        ("賬號", "帳號"),
        ("照著念", "照著唸"),
        ("磁盤", "磁碟"),
        ("硬盤", "硬碟"),
        ("壓縮包", "壓縮檔"),
        ("網盤", "雲端硬碟"),
        ("服務器", "伺服器"),
        ("自定義", "自訂"),
        ("音頻", "音訊"),
        ("視頻", "影片"),
        ("鼠標", "滑鼠"),
        ("在線", "線上"),
        ("只讀", "唯讀"),
        ("字符集", "字元集"),
        ("意見反饋", "意見回饋"),
        ("反饋", "意見回饋"),
        ("粘貼", "貼上"),
        ("黏貼", "貼上"),
        ("刷新", "重新整理"),
        ("加載", "載入"),
        ("支持", "支援"),
        ("鏈接", "連結"),
        ("窗口", "視窗"),
        ("密鑰", "金鑰"),
        ("數據", "資料"),
        ("手機流量", "行動數據"),
        ("行動資料", "行動數據"),
    ] {
        if out.contains(bad) {
            out = out.replace(bad, good);
        }
    }
    out
}

/// Converts remaining Simplified `里` to Traditional `裡` except in distance units and proper names.
fn convert_locative_li(s: &str) -> String {
    let chars: Vec<char> = s.chars().collect();
    let mut out = String::with_capacity(s.len());
    for (i, &ch) in chars.iter().enumerate() {
        if ch == '里' {
            let prev = i.checked_sub(1).map(|j| chars[j]);
            let next = chars.get(i + 1).copied();
            let keep = matches!(
                prev,
                Some('阿' | '餘' | '公' | '英' | '海' | '華' | '故' | '鄰' | '鄉' | '萬' | '千' | '百' | '巴' | '馬')
            ) || matches!(next, Some('程'));
            out.push(if keep { '里' } else { '裡' });
        } else {
            out.push(ch);
        }
    }
    out
}

fn tr_for(lang: u8, zh: &str, en: &str) -> String {
    match lang {
        EN => en.to_string(),
        HANT => zh_to_hant(zh),
        _ => zh.to_string(),
    }
}

/// The Chinese or the English, whichever the interface speaks.
pub fn tr(zh: &str, en: &str) -> String {
    tr_for(UI.load(Ordering::Relaxed), zh, en)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn language_tags() {
        assert_eq!(parse_ui_language("en"), EN);
        assert_eq!(parse_ui_language("en-US"), EN);
        assert_eq!(parse_ui_language("zh-Hans"), HANS);
        assert_eq!(parse_ui_language("zh-Hans-TW"), HANS);
        assert_eq!(parse_ui_language("zh-Hans-HK-u-ca-gregory"), HANS);
        assert_eq!(parse_ui_language("zh-CN"), HANS);
        assert_eq!(parse_ui_language("zh"), HANS);
        assert_eq!(parse_ui_language("zh-Hant"), HANT);
        assert_eq!(parse_ui_language("zh-Hant-TW"), HANT);
        assert_eq!(parse_ui_language("zh-TW"), HANT);
        assert_eq!(parse_ui_language("zh-HK"), HANT);
        assert_eq!(parse_ui_language("zh_MO"), HANT);
    }

    #[test]
    fn tr_follows_ui_language() {
        assert_eq!(tr_for(HANS, "简体中文界面", "Simplified Chinese interface"), "简体中文界面");
        assert_eq!(tr_for(HANT, "简体中文界面", "Simplified Chinese interface"), "簡體中文界面");
        assert_eq!(tr_for(EN, "简体中文界面", "Simplified Chinese interface"), "Simplified Chinese interface");
    }

    #[test]
    fn zh_to_hant_fixes_mediawiki_and_opencc_quirks() {
        assert_eq!(zh_to_hant("广告与广播剧推荐"), "廣告與廣播劇推薦");
        assert_eq!(zh_to_hant("开启后核对签名，这里三种云盘只用于这本书"), "開啟後核對簽名，這裡三種雲盤只用於這本書");
        assert_eq!(zh_to_hant("16 个中英自然旁白"), "16 個中英自然旁白");
        assert_eq!(zh_to_hant("最多只能添加 4 张图片"), "最多只能添加 4 張圖片");
        assert_eq!(zh_to_hant("在阅读页 Aa 里单独调整，7 天后再看，几乎看不见"), "在閱讀頁 Aa 裡單獨調整，7 天後再看，幾乎看不見");
        assert_eq!(zh_to_hant("阿里云百炼，二千余里"), "阿里雲百鍊，二千餘里");
        assert_eq!(zh_to_hant("正则表达式写得不对，源文件不可访问，先更新再导入"), "正規表示式寫得不對，原始檔案無法存取，先更新再匯入");
        let ui_sample = zh_to_hant("复制链接、粘贴密钥、刷新窗口，支持自定义服务器与压缩包，使用手机流量加载音频与视频数据，全屏只读模式");
        assert_eq!(
            ui_sample,
            "複製連結、貼上金鑰、重新整理視窗，支援自訂伺服器與壓縮檔，使用行動數據載入音訊與影片資料，全螢幕唯讀模式"
        );
        assert_eq!(zh_to_hant(&ui_sample), ui_sample, "zh_to_hant must stay idempotent on Taiwan UI terms");
        assert_eq!(zh_to_hant("意见反馈与反馈"), "意見回饋與意見回饋");
        assert_eq!(zh_to_hant("荧光笔占空间，网盘磁盘硬盘"), "螢光筆佔空間，雲端硬碟磁碟硬碟");
    }
}
