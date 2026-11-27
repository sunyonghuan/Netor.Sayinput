# -*- coding: utf-8 -*-
"""生成声母/带调韵母读音表 res/kws/pinyin-table.bin。

用途：为 C# 侧「唤醒词 → KWS 音素串」转换提供离线读音数据。运行时不依赖
Python 与任何拼音库，只读取本脚本产出的二进制表。

前置条件（仅开发机，不参与发布）：
  - Python 3.10+
  - pip install pypinyin（生成时实测 0.55.0）

用法（在仓库根执行）：
  python scripts/new-pinyin-table.py            # 生成并校验
  python scripts/new-pinyin-table.py --check    # 只校验现有表与 pypinyin 是否一致

退出码：0 成功；1 生成或校验失败。

副作用：覆盖写入 res/kws/pinyin-table.bin（约 44 KB），不联网、不改动其他文件。

表格式（小端，v1，详见 docs/语音唤醒/策划/01-唤醒词关键词生成规范.md §10）：
  header   20 字节：magic "SPT1" | uint16 版本 | uint16 声母数 | uint16 韵母数
                    | uint16 音节数 | uint32 起始码位 | uint32 字数
  initials 每项 uint8 长度 + ASCII 字节
  finals   每项 uint8 长度 + UTF-8 字节
  syllables 每项 uint8 声母下标 + uint8 韵母下标
  charMap  每个码位 uint16 音节下标，0xFFFF 表示无读音
"""
from __future__ import annotations

import hashlib
import struct
import sys
import unicodedata
from pathlib import Path

try:
    from pypinyin import Style, lazy_pinyin
except ImportError:  # pragma: no cover
    print("缺少 pypinyin，请先执行: pip install pypinyin", file=sys.stderr)
    raise SystemExit(1)

REPO = Path(__file__).resolve().parent.parent
OUT = REPO / "res" / "kws" / "pinyin-table.bin"
TOKENS = REPO / "models" / "kws-model" / "tokens.txt"

MAGIC = b"SPT1"
VERSION = 1
FIRST_CHAR = 0x4E00
CHAR_COUNT = 0x9FFF - 0x4E00 + 1  # URO 基本区 20992 字
NO_SYLLABLE = 0xFFFF

# 生成结果必须逐字节稳定的样本，任何漂移都说明 pypinyin 或取音策略变了
SAMPLES = {
    "小月": "x iǎo y uè",
    "你好小月": "n ǐ h ǎo x iǎo y uè",
}


def build_table() -> tuple[list[str], list[str], list[tuple[str, str]], list[int]]:
    """按 URO 码位顺序取默认读音，返回声母表、韵母表、音节表与码位映射。"""
    chars = [chr(c) for c in range(FIRST_CHAR, FIRST_CHAR + CHAR_COUNT)]
    initials = lazy_pinyin(chars, style=Style.INITIALS, strict=False)
    finals = lazy_pinyin(chars, style=Style.FINALS_TONE, strict=False)

    pairs: list[tuple[str, str]] = []
    for ch, ini, fin in zip(chars, initials, finals):
        ini = unicodedata.normalize("NFC", ini)
        fin = unicodedata.normalize("NFC", fin)
        # pypinyin 对无读音字符会把韵母回退成原字本身，据此判定为无读音
        pairs.append(("", "") if fin == ch else (ini, fin))

    syllable_list = sorted({p for p in pairs if p[1]})
    ini_index = {v: i for i, v in enumerate(sorted({p[0] for p in syllable_list}))}
    fin_index = {v: i for i, v in enumerate(sorted({p[1] for p in syllable_list}))}
    syl_index = {p: i for i, p in enumerate(syllable_list)}

    char_map = [syl_index.get(p, NO_SYLLABLE) for p in pairs]
    return (
        sorted(ini_index),
        sorted(fin_index),
        syllable_list,
        char_map,
    )


def encode(
    initials: list[str],
    finals: list[str],
    syllables: list[tuple[str, str]],
    char_map: list[int],
) -> bytes:
    if len(initials) > 0xFF or len(finals) > 0xFF or len(syllables) > 0xFFFE:
        raise ValueError("表规模超出 v1 格式上限")
    ini_index = {v: i for i, v in enumerate(initials)}
    fin_index = {v: i for i, v in enumerate(finals)}

    out = bytearray()
    out += MAGIC
    out += struct.pack("<HHHHII", VERSION, len(initials), len(finals), len(syllables), FIRST_CHAR, len(char_map))
    for s in initials:
        b = s.encode("ascii")
        out += bytes([len(b)]) + b
    for s in finals:
        b = s.encode("utf-8")
        out += bytes([len(b)]) + b
    for ini, fin in syllables:
        out += bytes([ini_index[ini], fin_index[fin]])
    for v in char_map:
        out += struct.pack("<H", v)
    return bytes(out)


def decode(data: bytes) -> tuple[list[str], list[str], list[tuple[str, str]], int, list[int]]:
    if data[:4] != MAGIC:
        raise ValueError("magic 不匹配")
    version, n_ini, n_fin, n_syl, first, n_char = struct.unpack_from("<HHHHII", data, 4)
    if version != VERSION:
        raise ValueError(f"版本不支持: {version}")
    pos = 20

    def read_all(count: int, enc: str) -> list[str]:
        nonlocal pos
        items = []
        for _ in range(count):
            ln = data[pos]
            pos += 1
            items.append(data[pos:pos + ln].decode(enc))
            pos += ln
        return items

    initials = read_all(n_ini, "ascii")
    finals = read_all(n_fin, "utf-8")
    syllables = []
    for _ in range(n_syl):
        syllables.append((initials[data[pos]], finals[data[pos + 1]]))
        pos += 2
    char_map = list(struct.unpack_from(f"<{n_char}H", data, pos))
    return initials, finals, syllables, first, char_map


def phonemize(word: str, table: tuple[list[str], list[str], list[tuple[str, str]], int, list[int]]) -> str | None:
    _, _, syllables, first, char_map = table
    tokens: list[str] = []
    for ch in word:
        code = ord(ch)
        if code < first or code >= first + len(char_map):
            return None
        idx = char_map[code - first]
        if idx == NO_SYLLABLE:
            return None
        ini, fin = syllables[idx]
        if ini:
            tokens.append(ini)
        tokens.append(fin)
    return " ".join(tokens)


def load_tokens() -> set[str] | None:
    if not TOKENS.exists():
        return None
    toks: set[str] = set()
    for line in TOKENS.read_text(encoding="utf-8").splitlines():
        parts = line.split()
        if parts:
            toks.add(parts[0])
    return toks


def main() -> int:
    check_only = "--check" in sys.argv[1:]

    if check_only:
        if not OUT.exists():
            print(f"表不存在: {OUT}", file=sys.stderr)
            return 1
        data = OUT.read_bytes()
    else:
        initials, finals, syllables, char_map = build_table()
        data = encode(initials, finals, syllables, char_map)
        OUT.parent.mkdir(parents=True, exist_ok=True)
        OUT.write_bytes(data)

    table = decode(data)
    initials, finals, syllables, first, char_map = table

    # 1) 与 pypinyin 全量逐字比对
    ref_init, ref_fin, ref_syl, ref_map = build_table()
    if ref_map != char_map or ref_syl != syllables:
        print("校验失败：表内容与 pypinyin 当前输出不一致", file=sys.stderr)
        return 1

    # 2) 结构自洽
    if char_map and (min(v for v in char_map if v != NO_SYLLABLE) >= len(syllables)):
        print("校验失败：charMap 存在越界下标", file=sys.stderr)
        return 1

    # 3) 固定样本逐字节比对
    for word, expected in SAMPLES.items():
        got = phonemize(word, table)
        if got != expected:
            print(f"校验失败：「{word}」期望 {expected!r} 实际 {got!r}", file=sys.stderr)
            return 1

    # 4) tokens.txt 覆盖（存在模型目录时才检查）
    toks = load_tokens()
    usable = len(syllables)
    missing = []
    if toks is not None:
        missing = [s for s in syllables if (s[0] and s[0] not in toks) or s[1] not in toks]
        usable -= len(missing)

    no_pron = sum(1 for v in char_map if v == NO_SYLLABLE)
    digest = hashlib.sha256(data).hexdigest()

    print(f"文件      : {OUT.relative_to(REPO)}")
    print(f"大小      : {len(data)} 字节")
    print(f"SHA256    : {digest}")
    print(f"码位范围  : U+{first:04X}..U+{first + len(char_map) - 1:04X}（{len(char_map)} 字）")
    print(f"声母/韵母 : {len(initials)} / {len(finals)}")
    print(f"音节      : {len(syllables)}（token 覆盖 {usable}）")
    print(f"无读音    : {no_pron} 字")
    if toks is None:
        print("tokens.txt: 未找到，跳过覆盖检查")
    elif missing:
        print(f"缺 token  : {len(missing)} 个音节 {missing[:5]}")
    else:
        print("tokens.txt: 全部音节均可命中")
    for word, expected in SAMPLES.items():
        print(f"样本      : {word} -> {phonemize(word, table)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
