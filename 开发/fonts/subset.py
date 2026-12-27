"""Regenerate optional WPF offline UI fallback subsets from Noto Sans SC.
Run with Python, fonttools==4.69.1 and the input file described in README.md.
The ordinary Windows build uses the checked-in generated TTFs.
"""
from pathlib import Path
from hashlib import sha256
from sys import argv
from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont

HERE = Path(__file__).resolve().parent
DEV = HERE.parent
SOURCE = Path(argv[1])
EXPECTED = "a3041811a78c361b1de50f953c805e0244951c21c5bd412f7232ef0d899af0da"
if sha256(SOURCE.read_bytes()).hexdigest() != EXPECTED:
    raise ValueError("Unrecognized Noto Sans SC source, check revision and license")

def sources(folder):
    return [f for f in folder.iterdir() if f.suffix.lower() in ('.ps1', '.cs', '.xaml')]

def generate(name, files, basic=False):
    text = "".join(p.read_text(encoding="utf-8-sig") for p in files)
    chars = set(range(32,127))
    chars.update(ord(c) for c in text if 127 < ord(c) < 65536)
    if basic:
        for hi in range(0xb0,0xd8):
            for lo in range(0xa1,0xff):
                chars.update(map(ord,bytes((hi,lo)).decode('gb2312','ignore')))
    font = TTFont(SOURCE, recalcTimestamp=False)
    original = font.getBestCmap()
    missing = [c for c in chars if 0x4e00 <= c <= 0x9fff and c not in original]
    if missing:
        raise ValueError("Uncovered UI ideographs: "+repr(missing))
    options = subset.Options()
    options.layout_features = []
    options.hinting = False
    options.name_IDs = [0,1,2,3,4,5,6,13,14,16,17]
    options.name_languages = [0x409]
    sub = subset.Subsetter(options)
    sub.populate(unicodes=chars.intersection(original))
    sub.subset(font)
    font = instantiateVariableFont(font, {"wght": 400}, inplace=True)
    family = "Offline Han UI"
    names = {1:family, 2:"Regular", 3:"OfflineHanUI-"+name,
             4:family, 6:"OfflineHanUI-Regular",16:family,17:"Regular"}
    table = font['name']
    table.names = [r for r in table.names if r.nameID not in names]
    for i,value in names.items():
        table.setName(value, i, 3, 1, 0x409)
    font.recalcTimestamp = False
    dest = HERE/(name+".ttf")
    font.save(dest)
    test=TTFont(dest)
    assert all(c in test.getBestCmap() for c in chars if 0x4e00<=c<=0x9fff)
    print(name,len(test.getBestCmap()),dest.stat().st_size,sha256(dest.read_bytes()).hexdigest())

common = [DEV/'src'/'RuntimeSupport.cs', DEV/'src'/'ProductInfo.cs', HERE/'OfflineFont.cs']
if (DEV/'setup').is_dir():
    generate('SetupHan', sources(DEV/'setup')+common)
generate('AppHan', sources(DEV/'src')+[HERE/'OfflineFont.cs',DEV.parent/'使用说明.md',DEV.parent/'网卡操作.ps1'],True)
