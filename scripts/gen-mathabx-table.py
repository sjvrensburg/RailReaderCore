#!/usr/bin/env python3
r"""Generate src/RailReader.Core/Services/MathabxGlyphs.Table.g.cs (issue #230).

The mathabx fonts (TeX-matha, TeX-mathb, TeX-mathx) are Type 1 fonts whose
built-in encoding names every slot after the T1 (Cork) character at that
position, so a PDF that embeds them without a ToUnicode map extracts as T1
placeholder text ("“" for "=", "p q" for "( )"). This script builds the table
Core uses to turn each placeholder back into the symbol mathabx draws there:

  slot -> TeX name   from mathabx.dcl (DeclareMathSymbol/Delimiter/Accent/Radical)
  size variants      from each font's TFM (NEXTLARGER chains, VARCHAR pieces)
  TeX name -> Unicode from unicode-math-table.tex, overridden by MANUAL below
                      (mathabx's own names, and choices unicode-math gets wrong
                      for a text layer, such as combining accents)
  placeholder -> slot from tests/fixtures/mathabx/slots.json: what PDFium and
                      PdfPig return for each slot of mathabx-codes.pdf, built
                      once without and once with \pdfgentounicode (the fixture
                      itself is the former). Re-measure it after a PDFium or
                      PdfPig upgrade changes glyph-name mapping: extract the
                      fixture, group each font's characters per glyph (PDFium:
                      same text object and origin) and pair them, in order,
                      with the codes the font's TFM lists.

Each table row was checked by eye against the glyph it names (render the
fixture beside the mapped character) when it was written; do the same for any
row you change.

Needs a TeX Live with the mathabx and unicode-math packages (and tftopl).
Usage: scripts/gen-mathabx-table.py [TEXMF-DIST]
"""
import collections, json, os, re, subprocess, sys, unicodedata

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TL = sys.argv[1] if len(sys.argv) > 1 else '/usr/share/texlive/texmf-dist'
OUT = os.path.join(ROOT, 'src/RailReader.Core/Services/MathabxGlyphs.Table.g.cs')
SLOTS = os.path.join(ROOT, 'tests/fixtures/mathabx/slots.json')

ZWSP = '\u200b'   # piece of a glyph already represented by a sibling slot
NOT = '\u0338'    # combining long solidus overlay
NONE = None       # declared, but Unicode has no single character for it

# TeX name -> Unicode. A value of length 2 ending in U+0338 is the canonical
# negation of its first character; it is used only where PDFium handed us two
# or more characters for the glyph, and falls back to U+FFFD otherwise. Where
# a variant differs from a Unicode character only in drawing (≦ for ≤, ⩽ for
# ≤, ⫅ for ⊆), the character with the same meaning is used: ≰ for \nleqq.
MANUAL = {
    # matha
    r'\circ': '∘', r'\coasterisk': '∗', r'\curt': '∗', r'\diamond': '⋄', r'\bullet': '∙',
    r'\divides': '∣', r'\neq': '≠', r'\notequiv': '≢', r'\notasymp': '≭', r'\notdivides': '∤',
    r'\hash': '⋕', r'\ndashv': '⊣' + NOT, r'\nDashv': '⫤' + NOT, r'\ndashV': '⫣' + NOT,
    r'\degree': '°', r'\second': '″', r'\third': '‴', r'\fourth': '⁗',
    r'\ssum': '∑', r'\sprod': '∏', r'\partialslash': '∂' + NOT, r'\emptyset': '∅',
    r'\nottop': '⊤' + NOT, r'\notbot': '⊥' + NOT, r'\notperp': '⊥' + NOT,
    r'\owns': '∋', r'\notowner': '∌', r'\varnotin': '∉', r'\varnotowner': '∌',
    r'\barin': '⋶', r'\ownsbar': '⋽', r'\squplus': NONE,
    r'\ocirc': '⊚', r'\oasterisk': '⊛', r'\ocoasterisk': NONE, r'\oleft': NONE, r'\oright': NONE,
    r'\otop': NONE, r'\obot': NONE, r'\ovoid': '○', r'\obackslash': '⦸', r'\otriangleup': NONE,
    r'\ldbrack': '⟦', r'\rdbrack': '⟧', r'\vvvert': '⦀', r'\notsign': '/',
    r'\varsubsetneq': '⊊', r'\varsupsetneq': '⊋', r'\nsubseteqq': '⊈',
    r'\nsupseteqq': '⊉', r'\varsubsetneqq': '⫋', r'\varsupsetneqq': '⫌',
    r'\nSubset': '⋐' + NOT, r'\nSupset': '⋑' + NOT,
    r'\ntriangleleft': '⋪', r'\ntriangleright': '⋫',
    r'\varleq': '≤', r'\vargeq': '≥', r'\nvarleq': '≰', r'\nvargeq': '≱',
    r'\nleqq': '≰', r'\ngeqq': '≱', r'\lvertneqq': '≨', r'\gvertneqq': '≩',
    r'\neqslantless': '≰', r'\neqslantgtr': '≱',
    r'\nlessapprox': '⪅' + NOT, r'\ngtrapprox': '⪆' + NOT,
    # arrow-building pieces: the arrow head carries the meaning
    r'\relbar': '⎯', r'\Relbar': '=', r'\mapstochar': '|', r'\mapsfromchar': '|',
    r'\Mapstochar': '|', r'\Mapsfromchar': '|', r'\rhook': ZWSP, r'\lhook': ZWSP,
    r'\updownharpoons': '⥮', r'\downupharpoons': '⥯',
    # mathb
    r'\dotdiv': '∸', r'\divdot': NONE, r'\udot': '·', r'\square': '□',
    r'\Asterisk': '✱', r'\bigast': '✱', r'\coAsterisk': NONE, r'\bigcoast': NONE,
    r'\circplus': NONE, r'\pluscirc': NONE, r'\convolution': NONE,
    r'\blackdiamond': '◆', r'\sqbullet': '▪', r'\bigvarstar': '✶',
    r'\topdoteq': '≐', r'\botdoteq': '⩦', r'\dotseq': '≑',
    r'\bumpedeq': '≏', r'\eqbumped': NONE, r'\Bumpedeq': '≎', r'\corresponds': '≙',
    r'\varhash': '#', r'\nDashV': '⫥' + NOT, r'\dashVv': NONE, r'\nVvash': NONE, r'\ndashVv': NONE,
    r'\Sun': '☉', r'\Mercury': '☿', r'\Venus': '♀', r'\Earth': '♁', r'\Mars': '♂',
    r'\Jupiter': '♃', r'\Saturn': '♄', r'\Uranus': '♅', r'\Neptune': '♆', r'\Pluto': '♇',
    r'\varEarth': '♁', r'\fullmoon': '○', r'\newmoon': '●', r'\rip': '✝',
    r'\Aries': '♈', r'\Taurus': '♉', r'\Gemini': '♊', r'\Leo': '♌', r'\Libra': '♎',
    r'\Scorpio': '♏',
    r'\doublecap': '⋒', r'\doublecup': '⋓', r'\sqdoublecap': '⩎', r'\sqdoublecup': '⩏',
    r'\boxdiv': NONE, r'\boxcirc': '⧇', r'\boxasterisk': '⧆', r'\boxcoasterisk': NONE,
    r'\boxleft': NONE, r'\boxright': NONE, r'\boxtop': NONE, r'\boxbot': NONE,
    r'\boxvoid': '□', r'\Box': '□', r'\boxslash': '⧄', r'\boxbackslash': '⧅',
    r'\boxtriangleup': NONE, r'\lcorners': NONE, r'\rcorners': NONE,
    r'\thickvert': '|', r'\varnotsign': '/',
    r'\nsqsubset': '⊏' + NOT, r'\nsqsupset': '⊐' + NOT,
    r'\varsqsubsetneq': '⋤', r'\varsqsupsetneq': '⋥',
    r'\sqsubseteqq': '⊑', r'\sqsupseteqq': '⊒', r'\nsqsubseteqq': '⋢', r'\nsqsupseteqq': '⋣',
    r'\sqsubsetneqq': '⋤', r'\sqsupsetneqq': '⋥', r'\varsqsubsetneqq': '⋤', r'\varsqsupsetneqq': '⋥',
    r'\sqSubset': NONE, r'\sqSupset': NONE, r'\nsqSubset': NONE, r'\nsqSupset': NONE,
    r'\smalltriangleup': '▵', r'\smalltriangledown': '▿', r'\blacktriangleup': '▲',
    r'\npreceq': '⋠', r'\nsucceq': '⋡',
    r'\ncurlyeqprec': '⋠', r'\ncurlyeqsucc': '⋡',
    r'\nprecsim': '≾' + NOT, r'\nsuccsim': '≿' + NOT,
    r'\nprecapprox': '⪷' + NOT, r'\nsuccapprox': '⪸' + NOT,
    r'\llcurly': '⪻', r'\ggcurly': '⪼',
    r'\leftleftharpoons': '⥢', r'\rightrightharpoons': '⥤', r'\upupharpoons': '⥣',
    r'\downdownharpoons': '⥥', r'\leftbarharpoon': '⥪', r'\rightbarharpoon': '⥬',
    r'\barleftharpoon': '⥫', r'\barrightharpoon': '⥭',
    r'\leftrightharpoon': '⥊', r'\rightleftharpoon': '⥋',
    r'\dlsh': '↲', r'\drsh': '↳', r'\looparrowdownleft': NONE, r'\looparrowdownright': NONE,
    r'\curvearrowleftright': NONE, r'\curvearrowbotleft': '⤹', r'\curvearrowbotright': '⤸',
    r'\curvearrowbotleftright': NONE, r'\circlearrowleft': '↺', r'\circlearrowright': '↻',
    r'\lefttorightarrow': NONE, r'\righttoleftarrow': NONE,
    r'\uptodownarrow': NONE, r'\downtouparrow': NONE,
    # mathx
    r'\lfilet': '|', r'\rfilet': '|', r'\smallsum': '∑', r'\smallprod': '∏', r'\smallcoprod': '∐',
    r'\complement': '∁', r'\boldcomplement': '∁', r'\boldcup': '∪', r'\boldcap': '∩',
    r'\boldZ': 'ℤ', r'\bigboldZ': 'ℤ',
    r'\braceld': ZWSP, r'\bracemd': '⏟', r'\bracerd': ZWSP, r'\bracexd': ZWSP,
    r'\bracelu': ZWSP, r'\bracemu': '⏞', r'\braceru': ZWSP, r'\bracexu': ZWSP,
    r'\bigplus': '+', r'\bigtimes': '×', r'\bigcomplementop': '∁', r'\bigsquplus': NONE,
    r'\bigcurlywedge': '⋏', r'\bigcurlyvee': '⋎',
    r'\intop': '∫', r'\iintop': '∬', r'\iiintop': '∭', r'\ointop': '∮', r'\oiintop': '∯',
    r'\bigominus': '⊖', r'\bigodiv': '⨸', r'\bigocirc': '⊚', r'\bigoasterisk': '⊛',
    r'\bigocoasterisk': NONE, r'\bigoleft': NONE, r'\bigoright': NONE, r'\bigotop': NONE,
    r'\bigobot': NONE, r'\bigovoid': '◯', r'\bigoslash': '⊘', r'\bigobackslash': '⦸',
    r'\bigotriangleup': NONE,
    r'\bigboxplus': '⊞', r'\bigboxminus': '⊟', r'\bigboxtimes': '⊠', r'\bigboxdiv': NONE,
    r'\bigboxdot': '⊡', r'\bigboxcirc': '⧇', r'\bigboxasterisk': '⧆', r'\bigboxcoasterisk': NONE,
    r'\bigboxleft': NONE, r'\bigboxright': NONE, r'\bigboxtop': NONE, r'\bigboxbot': NONE,
    r'\bigboxvoid': '□', r'\bigboxslash': '⧄', r'\bigboxbackslash': '⧅',
    r'\bigboxtriangleup': NONE,
}

# Accents are drawn as their own glyph, usually before the base, so a combining
# mark would attach to whatever precedes it. Use the spacing form instead.
SPACING = {
    '\u0300': '`', '\u0301': '´', '\u0302': 'ˆ', '\u0303': '˜', '\u0304': '¯', '\u0305': '‾',
    '\u0306': '˘', '\u0307': '˙', '\u0308': '¨', '\u030a': '˚', '\u030c': 'ˇ', '\u0311': '⁀',
    '\u20d6': '←', '\u20d7': '→', '\u20e1': '↔', '\u20db': '⃛', '\u0310': '˘',
}
ACCENT_OVERRIDE = {r'\widebar': '‾', r'\widearrow': '→', r'\wideparen': '⏜', r'\dddot': '⋯',
                   r'\ddddot': '⋯', r'\ring': '˚'}


def parse_dcl():
    text = open(f'{TL}/tex/generic/mathabx/mathabx.dcl', encoding='latin-1').read()
    slot = collections.defaultdict(list)
    h = r'\{(math[abx])\}\{"([0-9A-Fa-f]{2})\}'
    for line in text.splitlines():
        line = line.split('%')[0]
        if line.strip() == r'\endinput': break   # the "UNAVAILABLE" block after it is never read
        if m := re.search(r'\\DeclareMathSymbol\{([^}]*)\}\s*\{\d\}\s*' + h, line):
            slot[(m[2][-1], int(m[3], 16))].append((m[1].strip(), 'sym'))
        elif m := re.search(r'\\DeclareMathDelimiter\{([^}]*)\}\s*(?:\{\d\})?\s*' + h + r'\s*' + h, line):
            slot[(m[2][-1], int(m[3], 16))].append((m[1].strip(), 'del'))
            slot[(m[4][-1], int(m[5], 16))].append((m[1].strip(), 'del'))
        elif m := re.search(r'\\DeclareMathAccent\{([^}]*)\}\s*\{\d\}\s*' + h, line):
            slot[(m[2][-1], int(m[3], 16))].append((m[1].strip(), 'acc'))
        elif m := re.search(r'\\DeclareMathRadical\{([^}]*)\}\s*' + h + r'\s*' + h, line):
            slot[(m[2][-1], int(m[3], 16))].append((m[1].strip(), 'rad'))
            slot[(m[4][-1], int(m[5], 16))].append((m[1].strip(), 'rad'))
    return slot


def parse_tfm(fam):
    path = subprocess.run(['find', TL, '-name', f'math{fam}10.tfm'], capture_output=True, text=True).stdout.split()[0]
    pl = subprocess.run(['tftopl', path], capture_output=True, text=True).stdout
    def code(kind, v): return int(v, 8) if kind == 'O' else ord(v)
    chars, nxt, var = [], {}, {}
    for m in re.finditer(r'^\(CHARACTER (O|C) (\S+)\n(.*?)^   \)', pl, re.S | re.M):
        c = code(m[1], m[2]); chars.append(c)
        if n := re.search(r'\(NEXTLARGER (O|C) (\S+)\)', m[3]): nxt[c] = code(n[1], n[2])
        if v := re.search(r'\(VARCHAR(.*?)\n      \)', m[3], re.S):
            var[c] = [(p[1], code(p[2], p[3])) for p in re.finditer(r'\((TOP|MID|BOT|REP) (O|C) (\S+)\)', v[1])]
    return chars, nxt, var


def unicode_math():
    um = {}
    src = open(f'{TL}/tex/latex/unicode-math/unicode-math-table.tex').read()
    for m in re.finditer(r'\\UnicodeMathSymbol\{"([0-9A-F]+)\}\{\\(\w+)\s*\}', src):
        um.setdefault('\\' + m[2], chr(int(m[1], 16)))
    return um


def to_unicode(name, kind, um):
    if kind == 'acc' and name in ACCENT_OVERRIDE: return ACCENT_OVERRIDE[name]
    if name in MANUAL: u = MANUAL[name]
    elif name == '-': u = '\u2212'                    # MINUS SIGN, as text layers report CMSY's
    elif name == '*': u = '\u2217'                    # ASTERISK OPERATOR, likewise
    elif not name.startswith('\\'): u = name            # a literal: + - ( ) [ ] / < > = ...
    elif name in ('\\{', '\\lbrace'): u = '{'
    elif name in ('\\}', '\\rbrace'): u = '}'
    else: u = um.get(name, '?MISSING')
    if u and kind == 'acc' and u in SPACING: u = SPACING[u]
    return u


def main():
    slot, um = parse_dcl(), unicode_math()
    table, missing = {}, []
    for fam in 'abx':
        chars, nxt, var = parse_tfm(fam)
        sym = {}
        for c in chars:
            names = slot.get((fam, c))
            if not names: continue
            # first declaration that resolves wins (later ones are aliases / options)
            vals = [(n, to_unicode(n, k, um)) for n, k in names]
            ok = [v for n, v in vals if v != '?MISSING']
            if not ok: missing.append((fam, hex(c), names)); continue
            sym[c] = ok[0]
        # NEXTLARGER chains: every larger size draws the same symbol
        changed = True
        while changed:
            changed = False
            for c, n in nxt.items():
                if c in sym and n not in sym: sym[n] = sym[c]; changed = True
        # extensible pieces: one piece stands for the symbol, the rest are filler
        for c, pieces in var.items():
            if c not in sym: continue
            for i, (_, p) in enumerate(pieces):
                if p not in sym: sym[p] = sym[c] if i == 0 else ZWSP
        # in the font but reachable from no mathabx macro: nothing to name it by
        undeclared = [c for c in chars if c not in sym]
        if undeclared: print(f'math{fam}: undeclared, mapped to U+FFFD: {[hex(c) for c in undeclared]}', file=sys.stderr)
        for c in undeclared: sym[c] = NONE
        for c, v in sym.items():
            if v and v != ZWSP and unicodedata.category(v[0]).startswith('M'):
                print(f'math{fam} {hex(c)}: {v!r} starts with a combining mark', file=sys.stderr); sys.exit(1)
        table[fam] = sym
    if missing:
        for m in missing: print('no Unicode for', m, file=sys.stderr)
        sys.exit(1)

    # placeholder -> slot, from the PDFium measurement on the fixture
    variants = json.load(open(SLOTS))
    placeholder = collections.defaultdict(set)
    for v in variants.values():
        for c, seq in v.items(): placeholder[''.join(map(chr, seq))].add(int(c))

    emit(table, placeholder)


def cs(s):
    if s is None: return 'null'
    # C#'s \u takes exactly four hex digits; a code point beyond the BMP needs \U.
    return '"' + ''.join(ch if 0x20 <= ord(ch) < 0x7f and ch not in '"\\'
                         else f'\\u{ord(ch):04X}' if ord(ch) <= 0xFFFF else f'\\U{ord(ch):08X}'
                         for ch in s) + '"'


def comment(s):
    if s is None: return 'no Unicode equivalent'
    return ' '.join(f'U+{ord(ch):04X}' for ch in s) + (' ' + unicodedata.name(s[0], '') if s != ZWSP else ' (filler)')


def emit(table, placeholder):
    out = ['// <auto-generated>',
           '// Generated by scripts/gen-mathabx-table.py from mathabx.dcl, the mathabx TFMs,',
           '// unicode-math-table.tex and tests/fixtures/mathabx/slots.json. Do not edit by hand.',
           '// </auto-generated>',
           '#nullable enable',
           'using System.Collections.Generic;',
           '',
           'namespace RailReader.Core.Services;',
           '',
           'internal static partial class MathabxGlyphs',
           '{']
    for fam in 'abx':
        out.append(f'    // TeX-math{fam}: slot -> symbol. A missing slot is not in the font; null is a')
        out.append('    // declared symbol with no Unicode equivalent.')
        out.append(f'    private static readonly Dictionary<byte, string?> s_math{fam} = new()')
        out.append('    {')
        for c in sorted(table[fam]):
            out.append(f'        [0x{c:02X}] = {cs(table[fam][c])}, // {comment(table[fam][c])}')
        out.append('    };')
        out.append('')
    out.append('    // What the text layer reports for each slot of the (shared) built-in encoding,')
    out.append('    // with or without a glyph-name-derived ToUnicode map. A slot whose T1 glyph is a')
    out.append('    // ligature arrives as several characters with one origin. "\\u00DF" is both slots')
    out.append('    // 0xDF (SS, without ToUnicode) and 0xFF (germandbls).')
    out.append('    private static readonly Dictionary<string, byte[]> s_placeholders = new(System.StringComparer.Ordinal)')
    out.append('    {')
    for seq in sorted(placeholder, key=lambda s: (min(placeholder[s]), s)):
        slots = ', '.join(f'0x{c:02X}' for c in sorted(placeholder[seq]))
        out.append(f'        [{cs(seq)}] = [{slots}],')
    out.append('    };')
    out.append('')
    out.append('    // Declared here, after s_placeholders: static initialisers run in textual order')
    out.append('    // within a file, but their order across partial files is undefined.')
    out.append('    private static readonly Dictionary<string, byte[]>.AlternateLookup<System.ReadOnlySpan<char>> s_lookup =')
    out.append('        s_placeholders.GetAlternateLookup<System.ReadOnlySpan<char>>();')
    out.append('}')
    open(OUT, 'w', encoding='utf-8').write('\n'.join(out) + '\n')
    print('wrote', OUT)


if __name__ == '__main__':
    main()
