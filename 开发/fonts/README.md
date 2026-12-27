# 离线中文字形

中文 Windows 优先使用系统的 Microsoft YaHei UI。部分英文和精简系统没有简体中文字体。程序和安装向导各自内嵌一个静态字形子集，供 WPF 从程序集读取，无需联网或安装字体。应用子集覆盖程序自带的中文文案及 GB 2312 一级汉字。自定义名称中的生僻字和部分系统弹窗仍需相应的 Windows 语言字体。

两个子集均来自 [Noto Sans SC](https://github.com/google/fonts/tree/main/ofl/notosanssc)，由 Adobe 和 Google 等贡献者制作。修改后的字体名称为 Offline Han UI，按 [SIL Open Font License 1.1](OFL.txt) 分发。许可与版权信息包含在源码及 EXE 的 `OFL.txt` 资源中。

一般构建直接使用仓库内的 `AppHan.ttf` 和 `SetupHan.ttf`。更新中文文案后可按以下步骤重新生成。

1. 取得原始 [NotoSansSC 可变字体](https://raw.githubusercontent.com/google/fonts/main/ofl/notosanssc/NotoSansSC%5Bwght%5D.ttf)。支持的输入文件 SHA-256 为 `A3041811A78C361B1DE50F953C805E0244951C21C5BD412F7232EF0D899AF0DA`。
2. 使用安装有 `fonttools==4.69.1` 的 Python 环境，运行 `python subset.py <原始字体文件>`。脚本只接受已核对的输入文件，生成常规字重，删去未使用字形，重命名字体并检查中文覆盖。
3. 重新构建，检查字体资源及未安装简体中文字体的 Windows 界面。
