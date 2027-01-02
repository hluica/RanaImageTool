# RanaImageTool

[![.NET 10.0](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![GitHub Release](https://img.shields.io/github/v/release/hluica/RanaImageTool)](https://github.com/hluica/RanaImageTool/releases/latest)

RanaImageTool 是一个 .NET 10 命令行全局工具，用于批量扫描目录、在 JPEG/WebP 与 PNG 之间转换，以及编辑 JPEG/PNG 的 PPI 元数据。5.2.2 只接受标准静态图片，并对输出冲突、事务回滚、分辨率来源和内存预算提供明确契约。

> [!IMPORTANT]
> Windows 与 Linux 是发布门禁平台；macOS 不在必需 CI 检查中。发布包只通过 GitHub Release 提供，不发布到 NuGet.org。

## 功能概览

- `scan`：按扩展名只读统计目录中的 JPEG、PNG、WebP 文件，并单独报告不可读、隐藏和符号链接项。
- `webp`：把静态 WebP 转换为静态 PNG，成功提交后删除源文件。
- `convert`：把静态 JPEG 转换为静态 PNG，成功提交后删除源文件。
- `setppi`：修改 JPEG/PNG 的 PPI 元数据，不重编码像素；可按固定值或按显示宽度线性计算。
- 交互终端进度：在保留全部稳定日志的同时显示扫描、检查、暂存与提交阶段进度；重定向和脚本环境保持纯文本。

## 系统要求

- 运行：.NET 10 运行时（工具目标框架为 `net10.0`）。
- 构建：.NET SDK 10.0.404，由仓库根目录的 `global.json` 固定；`rollForward` 为 `disable`。
- 门禁平台：Windows、Linux。macOS 不作为必需检查。
- 第三方许可证：Release 构建和打包需要仓库中的 `sixlabors.lic`，该文件不得打包进分发包。

## 安装

### 从 GitHub Release 安装

1. 从 [GitHub Releases](https://github.com/hluica/RanaImageTool/releases) 下载 `RanaImageTool.5.2.2.nupkg` 与 `RanaImageTool.5.2.2.nupkg.sha256`。
2. 在下载目录校验 SHA-256：`sha256sum -c RanaImageTool.5.2.2.nupkg.sha256`（Linux）或 `shasum -a 256 -c RanaImageTool.5.2.2.nupkg.sha256`（macOS/兼容环境）。
3. 安装并检查版本：

```bash
dotnet tool install --global RanaImageTool --add-source <下载目录> --version 5.2.2
RanaImageTool --version
```

有 Git 提交信息的构建应输出 `5.2.2+<40 位小写提交哈希>`。

### 从源码构建

```bash
dotnet restore RanaImageTool.slnx --locked-mode
dotnet format RanaImageTool.slnx --no-restore --verify-no-changes
dotnet build RanaImageTool.slnx -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true
dotnet pack RanaImageTool.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true
dotnet tool install --global RanaImageTool --add-source ./nupkg --version 5.2.2
```

本地生成的 `nupkg/` 不参与发布；发布包由 CI 从干净 checkout 构建。

## 命令与选项

```text
RanaImageTool <command> [options]
RanaImageTool --help | -h
RanaImageTool --version | -v
```

命令名和选项严格区分大小写。长选项支持 `--name value` 与 `--name=value`，短选项支持 `-p value` 与 `-p=value`。未知命令、未知选项、多余位置参数、缺少值、非法取值、互斥选项同时出现均返回退出码 2，且不扫描文件、不创建目录或文件。`-v` 只表示版本，不是 verbose；help/version 返回 0。

### 图像命令的公共选项

适用于 `webp`、`convert`、`setppi`：

| 选项 | 默认值 | 规则 |
| --- | --- | --- |
| `-p, --path <PATH>` | 当前工作目录 | 必须存在且可读的目录；根目录本身是符号链接或目录联接时解析到目标。递归处理子目录。 |
| `--memory-budget <INT>` | `1024` | 单位 MiB，范围 64–16384（含端点）；详见“内存预算与并发”。 |
| `--include-hidden` | 关闭 | 纳入 Hidden/System 文件与目录；根内符号链接和目录联接始终跳过。 |
| `--verbose` | 关闭 | 转换类命令在 stderr 输出实时逐项诊断（`start`、`ok`、`failed`）；`scan` 列出跳过项和不可读路径；均不显示动态进度。仅未预期内部异常追加完整堆栈。 |
| `--quiet` | 关闭 | 抑制 stdout 的 INFO/SUCCESS/动态进度和 stderr 的 WARNING；不抑制错误、失败项、部分成功、取消信息、已提交路径和 scan 表格。 |

`--verbose` 与 `--quiet` 互斥，同时出现返回 2。`--memory-budget` 不被 `scan` 接受。

所有命令都不提供覆盖或改名开关：目标路径固定由源文件所在目录和输出扩展名推导，任何目标冲突都会在写入前失败。详见“输出目标与冲突”。

### `webp`

只选择扩展名为 `.webp` 的常规文件，输入内容必须是单帧静态 WebP，输出为静态 PNG；成功后删除源文件。实际内容不是 WebP 时该文件失败，不改扩展名、不转码为其他格式。

### `convert`

只选择扩展名为 `.jpg`、`.jpeg` 的常规文件，输入内容必须是静态 JPEG（基线或渐进式），输出为静态 PNG；成功后删除源文件。实际内容不是 JPEG 时该文件失败。`convert` 是唯一的 JPEG 转 PNG 命令名。

### `setppi`

只选择扩展名为 `.jpg`、`.jpeg`、`.png` 的常规文件，实际内容只允许静态 JPEG 或静态 PNG。

| 选项 | 默认值 | 规则 |
| --- | --- | --- |
| `--val [PPI]` | 未指定模式时使用线性模式 | 不带数值的 `--val` 固定为 144；显式数值必须是 1–65535 的整数。显式 0、负数、小数、非数字或超出范围返回 2。 |
| `--linear` | 与 `--val` 都未显式出现时启用 | 按定向后显示宽度计算 `min(65535, max(1, trunc(displayWidth / 10)))`。 |

- `--linear` 与 `--val` 同时显式出现返回 2。
- 显示宽度按 EXIF/eXIf Orientation 判断，5–8 交换宽高；`setppi` 不旋转、不重采样像素，并保留有效方向标签。
- 同扩展名时原地替换，不视为冲突；目标保留原文件扩展名及大小写（`.jpg` 仍为 `.jpg`，`.jpeg` 仍为 `.jpeg`，`.png` 仍为 `.png`）。
- 同扩展名文件始终原地更新；扩展名错配产生的目标路径已存在，或与其他输入源/已计划目标冲突时，整批零写入并退出 1。
- 内容与扩展名错配时纠正：JPEG 使用 `.jpg`，PNG 使用 `.png`；例如 `.jpg` 中实际是 PNG 时输出 `.png` 并删除原 `.jpg`，`.png` 中实际是 JPEG 时输出 `.jpg` 并删除原 `.png`。
- `.webp` 文件不会被 `setppi` 选中；扩展名匹配但内容为 WebP、GIF、TIFF 等时该文件失败。
- 成功输出不重编码：JPEG 保留原 SOS 到 EOI 的压缩扫描数据，PNG 保留原 IDAT 字节。

### `scan`

只读扫描，不修改文件、不创建事务目录、不读取图片像素内容，也不验证内容是否与扩展名一致。

| 选项 | 默认值 | 规则 |
| --- | --- | --- |
| `-p, --path <PATH>` | 当前工作目录 | 同公共路径规则。 |
| `--include-hidden` | 关闭 | 纳入 Hidden/System 文件和目录；符号链接/目录联接仍跳过。 |
| `--verbose` | 关闭 | 在 stderr 列出每个不可读文件和不可读目录的路径。 |
| `--quiet` | 关闭 | 抑制 INFO/WARNING；表格、错误和不可读信息仍输出。 |

`scan` 按扩展名统计：`.jpg`/`.jpeg` 计为 JPEG，`.png` 计为 PNG，`.webp` 计为 WebP，扩展名不区分大小写。它会尝试以只读方式打开每个匹配文件以判断可读性，随后关闭；不验证真实格式。

`Count` 包含不可读文件，`Unreadable` 是其子集。不可读目录不进入格式计数。表格固定为 `Format`、`Count`、`Unreadable`，行固定为 JPEG、PNG、WebP、Total；表格之后单独输出隐藏文件/目录、符号链接/联接、不可读目录的跳过数量。示例：

```text
Format  Count  Unreadable
JPEG    824    0
PNG     156    0
WebP    2225   0
Total   3205   0

Hidden files: 0
Hidden directories: 0
Symbolic links/junctions: 0
Unreadable directories: 0
```

## 输出目标与冲突

所有图像命令只接受一个根目录，不提供输出目录、输出文件或冲突策略选项。目标路径固定为源文件同目录下的确定性名称：`webp`/`convert` 把扩展名替换为 `.png`；`setppi` 同扩展名保持原名，内容与扩展名错配时只纠正为 `.jpg` 或 `.png`。本工具不会为目标分配 `name (n).ext` 等替代名称，也不会覆盖、删除或写穿任何既有目标。

输出计划按规范化全路径的 `StringComparer.Ordinal` 排序，顺序不依赖并发完成顺序。冲突判定固定为失败：

| 情形 | 行为 |
| --- | --- |
| 目标已存在且是普通文件、符号链接/联接、目录或无法安全检查的条目 | 退出 1，不修改既有目标，零写入 |
| 批内多个输入映射同一目标 | 退出 1，零写入 |
| 目标等于另一输入的源路径 | 退出 1，零写入 |
| 目标就是本项源路径（仅同扩展名 `setppi`） | 原地更新，不视为冲突 |

- 所有目标冲突在任何处理或写入开始前整批判定；存在冲突时不创建事务目录，源文件与既有目标字节不变。
- 提交阶段开始前会再次对整批目标复检；若暂存期间出现新目标、批内竞争或源目标交叉，整批不产生最终变更，清理暂存并退出 1，新出现的既有目标保持原样。
- 程序按文件系统语义判断路径身份，不使用大小写不敏感字符串比较替代文件身份判断；大小写敏感卷保留大小写不同路径的差异。
- 输出与源文件位于同一目录，只使用同目录内的重命名提交。
- 同扩展名 `setppi` 的源路径同时是目标路径，保留该原地更新例外；扩展名错配的 `setppi` 输出仍按上述规则检查既有目标和源-目标交叉。

## 输出事务、失败与恢复

每个有待提交输出的目录会在暂存开始时创建私有目录 `.rana-image-tool-txn-<32 位随机十六进制>`。输出先写入事务目录中的暂存文件，完整写入、刷新到磁盘（`Flush(true)`）并通过完整校验后才进入提交阶段。最终路径不会出现 0 字节、截断或未识别的图片。

- 暂存阶段不直接写最终路径，不使用最终目标名作临时文件。
- 提交阶段按输入顺序逐项执行：移动源到源备份 → 把暂存输出移到最终目标 → 写入 `committing` 状态并刷新 → 删除源备份 → 写入 `committed` 状态并刷新。同扩展名 `setppi` 也先保留源备份再替换。
- 删除源备份未成功（包括删除失败）时，该项按相反顺序回滚：删除刚放置的目标、恢复源备份、删除暂存文件；该项记为失败，最终按失败规则返回 1。
- 源备份删除成功后不得回滚源。若清单写入失败，记录“已提交但清理失败”、保留事务目录并在 stderr 报告，最终返回 1。
- 已成功提交的其他项不回滚；某项异常时按项回滚后继续处理其余项。
- 清理失败不会覆盖原本的非零错误或退出码；若原本成功的提交出现事务目录/清单/备份清理失败，最终退出码改为 1 并报告残留事务目录路径。
- 提交阶段开始前收到 Ctrl+C 时回滚并清理暂存，不改变最终输出，返回 130。提交阶段开始后不响应取消，按提交结果返回 0 或 1，不返回 130。

### 遗留事务目录的检测与人工恢复

进程被强制结束、断电或系统崩溃可能留下 `.rana-image-tool-txn-*` 目录。后续任何批处理命令或 `scan` 在指定根目录下发现该目录时，会在处理前停止并报告路径、返回 1；`scan` 以不完整报告并返回 1。程序不会静默删除或把它当作成功处理。

恢复前先停止该目录上的所有批处理命令，并复制事务目录作为备份。每个事务目录包含 UTF-8 JSON 文件 `manifest.json`，顶层字段包含 `version`、事务标识和 `items`；每个 item 记录 `index`、`sourcePath`、`desiredTargetPath`、`targetPath`、`stageFile`、`sourceBackupFile`、`state`、`isInPlace`。两个文件名（`stageFile`、`sourceBackupFile`）都是事务目录内的相对文件名，禁止把它们解析到事务目录之外。`state` 的取值及处理规则：

1. `staged`：回滚该项。若 `sourceBackupFile` 存在且 `sourcePath` 已缺失，先把源备份移回源路径（目标路径仍被本次新输出占用时，仅在确认该输出属于本次暂存结果且未被其他程序改动后才移除）；最后删除暂存文件与空备份。
2. `committing` 且源备份仍存在：按 `staged` 回滚。
3. `committing` 且源备份不存在：源删除已经完成，按已提交处理；确认目标存在且属于本次输出后，清理遗留暂存文件，保留最终目标。
4. `committed`：保留最终目标，只清理遗留暂存文件。
5. `failed`：该项已完成逐项回滚；确认源、目标与备份状态后删除暂存与备份残留，无法确认时停止并报告。
6. 状态缺失、字段缺失、路径无法解析、源备份和源路径同时缺失、目标路径被占用，或目标已被其他程序改动：立即停止并报告路径，不得覆盖。无法确认目标是否是本次放置的输出时，同样停止并保留现场。

恢复完成并确认所有 item 已处理后，手工删除空的事务目录与 `manifest.json`，再重新运行 `scan` 或批处理命令确认没有残留事务目录。清理失败时保留事务目录和清单，先解决权限/占用问题再重试。

## 静态格式与校验

| 命令 | 扩展名筛选 | 允许的实际内容 | 输出 |
| --- | --- | --- | --- |
| `webp` | `.webp` | 单帧静态 WebP | 静态 PNG |
| `convert` | `.jpg`、`.jpeg` | 静态 JPEG（基线或渐进式） | 静态 PNG |
| `setppi` | `.jpg`、`.jpeg`、`.png` | 静态 JPEG 或静态 PNG | 同格式静态 JPEG/PNG |
| `scan` | `.jpg`、`.jpeg`、`.png`、`.webp` | 只按扩展名计数，不解码 | 仅终端表格 |

- 任何不在该命令允许集合中的实际内容都作为该文件的失败项，不尝试降级、转码或改用其他解码器。
- **JPEG**：以 SOI（`FF D8`）开始，所有段长度有效且不越界，包含 SOF 与至少一个 SOS，并以 EOI（`FF D9`）作为最后两个字节。EOI 后有任何尾随数据、截断、缺少 EOI、段长度越界、多图/MPO 附加图或损坏熵流都失败。基线 JPEG 与渐进式 JPEG 均支持。
- **PNG**：验证 8 字节签名；IHDR 必须是第一个块；每个块的长度、边界和 CRC32 必须正确；至少有一个 IDAT；IEND 必须是最后一块且之后没有尾随字节。出现 `acTL`、`fcTL`、`fdAT` 时视为 APNG 并失败。
- **WebP**：RIFF 头声明的文件大小必须等于实际长度，文件头必须是 `RIFF....WEBP`；只能是单帧静态 WebP，出现 `ANIM`、`ANMF` 或多帧信息时失败。
- `webp`、`convert`、`setppi` 都执行完整解码验证；`setppi` 在验证后直接从原始字节改写元数据，不重编码像素。
- 所有输出（包括 `setppi` 的 JPEG/PNG）在提交前都通过 ImageSharp 完整解码、静态性检查和对应容器结构校验；该校验不重编码已生成的输出。
- `webp`/`convert` 的输出必须是静态 PNG，不得生成 APNG。
- 结构、CRC、静态性、解码、截断或尾随校验失败时，只产生失败项：不写目标、不删除源、不留下事务文件。

## PPI、DPI 与方向

### 写出的单一来源

**JPEG（仅 `setppi`）**：只以 EXIF 作为分辨率来源。

- 不存在 EXIF 时创建 EXIF。
- 写入 `XResolution = target / 1`、`YResolution = target / 1`、`ResolutionUnit = 2`（英寸），并保留原有其他 EXIF 标签。
- 若存在 JFIF APP0，保留 APP0 的头部和缩略图等必要字段，但把 `units` 置为 0、`Xdensity` 与 `Ydensity` 置为 1，使 JFIF 不再携带绝对 PPI；不存在 APP0 时不创建。
- 不删除或重编码压缩扫描数据。

**PNG（`setppi` 与转换输出）**：只以 pHYs 作为分辨率来源。

- 删除所有旧 pHYs，紧接 IHDR 后写入一个 pHYs：`pixelsPerUnitX = pixelsPerUnitY = round(targetPpi / 0.0254)`，`unit = 1`，并重算 CRC。
- 若存在 eXIf，删除 `XResolution`（0x011A）、`YResolution`（0x011B）和 `ResolutionUnit`（0x0128）标签，重写 eXIf 长度/CRC；没有剩余标签时删除整个 eXIf 块；不存在 eXIf 时不创建。
- 保留 IDAT 与其他非分辨率块；不重编码 PNG。

**转换输出（JPEG/WebP → PNG）**只写 pHYs（有效 DPI，缺省 72），不得保留 eXIf 分辨率标签；保留 ICC、COM 与其他非分辨率 EXIF 信息。

### 有效 DPI 读取与默认值

有效 DPI 范围固定为 1–65535。来源值不是有限正整数、X/Y 不相等、无法换算或换算后越界时视为无效。转换时的读取优先级：

1. **JPEG**：先读 EXIF 有效 X/YResolution（`ResolutionUnit=2` 为英寸；`=3` 为厘米，按 `/ 2.54` 换算）；无有效 EXIF 时读 JFIF 绝对密度（`unit=1` 为像素/英寸，`unit=2` 为像素/厘米并按 `/ 2.54` 换算，且 X/Y 相等）。
2. **WebP**：读取 EXIF 有效分辨率。
3. **PNG**：先读 pHYs（`unit=1` 且 X/Y 相等，PPI = ppm × 0.0254）；无效时读 eXIf 有效分辨率。
4. 均无效时使用 72 PPI。

PNG pHYs 回写使用 `round(effectivePpi / 0.0254)`：72 PPI 对应 2835 ppm，150 PPI 对应 5906 ppm，300 PPI 对应 11811 ppm。`setppi` 的目标 PPI 不受输入旧 PPI 影响；旧值损坏或冲突不会阻止按目标值重写。

### Orientation

- 只承认 EXIF/eXIf Orientation 1–8；其他值按 1 处理，并在写出时删除该方向标签。
- `convert`/`webp` 先按 Orientation 自动定向，输出物理尺寸使用定向后的宽高，并移除输出中的 Orientation 标签；不会同时保留“已旋转像素 + 原方向标签”。
- `setppi` 不旋转、不重采样像素，保留有效的原方向标签；线性 PPI 使用定向后的显示宽度（5–8 交换宽高），不使用存储宽度。
- 转换输入的有效 DPI 和方向读取发生在自动定向之前；方向只影响显示宽高，不改变像素密度数值的选取。

## 扫描、目录遍历与路径安全

批处理与 `scan` 共用同一受控遍历器：

- 用户给出的根目录本身是符号链接或目录联接时允许跟随并解析到目标；根不存在、不是目录或无法枚举时返回 1。
- 根目录内部的任何符号链接、目录联接或其他重解析点都跳过，不进入、不读取、不作为候选；计入跳过数量并输出警告。不会通过链接越过指定根目录。
- 隐藏/System 项默认跳过并计数；`--include-hidden` 时纳入。该规则不改变符号链接始终跳过的规则。
- 对每个目录分别捕获不可读错误并继续处理其他目录；不可读目录单独报告，不进入格式计数。
- 不可读的匹配文件在批处理中记为失败项；在 `scan` 中计入 `Count` 并计入 `Unreadable`。
- 每个目录内的条目按规范化全路径的 `StringComparer.Ordinal` 排序。
- 发现遗留 `.rana-image-tool-txn-*` 目录时，批处理和 `scan` 均在处理前停止并返回 1；检测覆盖根内所有真实目录，不受隐藏开关或扩展名筛选影响，不跟随符号链接。
- 根目录内部的符号链接和目录联接始终跳过；不跟随它们越过指定根目录。

## 内存预算与并发

- `--memory-budget` 单位为 MiB，默认 1024，范围 64–16384（含端点）。
- 每个候选在完整读取前先读取文件头得到真实格式、宽高和静态性，再按固定公式计费：`billedBytes = inputFileLength + 32L * width * height + 4 MiB`，全部使用 checked long；溢出即该项失败。
- 完整读取前必须取得该候选的预算租约；租约覆盖完整输入读取、处理、暂存输出写入与校验，直到输入内存流释放且暂存输出关闭。
- 单项计费大于总预算时，在完整读取前失败，错误包含源路径、估算字节与预算字节；不分配该图的完整像素/文件缓冲。
- 输出直接写入事务目录的暂存文件，不把所有输出流累积到内存结果通道。
- 并发固定为 `max(1, Environment.ProcessorCount - 1)` 个工作处理器，不提供并行度选项。
- `RecyclableMemoryStreamManager` 的空闲池上限为小池 64 MiB、大池 128 MiB，单缓冲上限 128 MiB。
- 预算控制的是图片工作集估算，不是整个进程的硬 RSS 上限。
- Linux 性能作业使用 12 张 2000×2000 JPEG 和默认预算运行转换，要求工具进程峰值 RSS 不超过 1 GiB（1,048,576 KiB），并断言任一时刻活跃租约计费不超过预算。

## 输出、日志与退出码

stdout 写 `[INFO]`、`[SUCCESS]`、TTY 下的进度和 `scan` 结果表；stderr 写 `[WARNING]`、`[ERROR]`、`[PARTIAL]`、`[CANCELLED]`、失败项、已提交路径和详细信息。stdout 与 stderr 各自在是交互终端时通过 Spectre.Console 标准通路以标准 16 色为标签着色；`NO_COLOR` 非空、`TERM=dumb` 或该流被重定向时不输出任何 ANSI 控制序列、进度条或旋转指示，这些场景的稳定输出与纯文本模式逐字一致。启用动态进度的交互 stdout 还会包含进度帧和光标控制序列，因此不能对包含动态进度的原始流做 ANSI 剥离后与纯文本输出逐字比较；稳定日志的内容、顺序和通道不变。路径中的控制字符显示为 `U+XXXX`。

### 进度显示

满足全部条件时，命令在现有 v5 稳定输出之上**叠加**阶段进度；进度条只写 stdout，不替换、不删除、不合并任何阶段日志、警告、错误、汇总、失败列表或 `scan` 表格：

1. stdout 是交互终端（不是重定向）；
2. stdout 允许 ANSI/颜色（`NO_COLOR` 为空且 `TERM` 不为 `dumb`）；
3. 命令没有 `--quiet`；
4. 命令没有 `--verbose`；
5. 阶段有可展示进度（确定阶段总数大于 0；不确定阶段在开始时显示 spinner）。

stderr 是否为 TTY、`NO_COLOR` 或 `TERM` 不改变 stdout 是否显示进度；stdout 被重定向时即使 stderr 是终端也不会在 stderr 补画进度。help/version、参数错误和没有可展示阶段的情况不启动进度。

| 命令 | 阶段 | 进度计数 |
| --- | --- | --- |
| `webp`、`convert`、`setppi` | `Scanning` | 不确定 spinner，包住目录遍历；结束后照常输出 `[INFO] Scan complete...` |
| `webp`、`convert`、`setppi` | `Inspecting` | 总数 = 待检查文件数；每个文件检查结束计数一次，成功、不可读和格式不符都计数 |
| `webp`、`convert`、`setppi` | `Processing` | 总数 = 已准备候选数；预算超限、读取/解码/暂存/校验失败都计数 |
| `webp`、`convert`、`setppi` | `Committing` | 总数 = 暂存成功项数；按事务逐项提交结果计数，成功、回滚失败或被前项停止都计数一次 |
| `scan` | `Scanning` | 不确定 spinner，包住目录遍历 |
| `scan` | `Checking files` | 总数 = 遍历到的匹配文件数；不可读文件也计数 |

进度以阶段为粒度：前一阶段日志写完后才进入 live 区域，阶段结束、取消或异常时先清理 live 区域，再写后续阶段日志或 `[CANCELLED]`；live 期间不写稳定日志，不嵌套进度阶段。默认使用 `AutoClear(true)` 的临时进度区域，最终屏幕只保留原有稳定日志，不保留额外的完成进度行。进度条只使用标准 16 色：处理中/未完成黄色、完成绿色、余量灰色；不使用真彩色、256 色或 Windows 主题色。ETA 是近似值，不能作为业务判断依据；不做单文件内部的字节级或像素级进度。

`--verbose` 关闭动态进度，以完整保留实时 stderr 诊断；`--quiet` 关闭动态进度并抑制 INFO/SUCCESS/WARNING。进度是表现层：进度启动或刷新失败不会记入候选失败，也不会改变文件事务结果、失败列表或退出码。

### 终端颜色与帮助

终端输出通过项目已使用的 Spectre.Console 标准通路呈现：组合根为 stdout 与 stderr 分别创建 `IAnsiConsole`，交互终端且未设置 `NO_COLOR`、`TERM` 不为 `dumb` 时使用 `AnsiSupport.Yes` 与 `ColorSystemSupport.Standard`，否则使用 `AnsiSupport.No` 与 `ColorSystemSupport.NoColors`。创建控制台时关闭 Spectre 默认 enricher，避免 CI 环境覆盖显式能力；日志控制台固定输出宽度避免自动折行，进度控制台按实际终端宽度布局且阶段结束后不改变日志宽度或光标状态；所有动态文本都经 `Markup.Escape` 转义。

颜色因此固定为标准 16 色，不依赖真彩色或 256 色能力探测；声明 `xterm-256color` 的 macOS Terminal.app、Windows Terminal 与 Linux 终端都按同一规则渲染。

| 元素 | 样式 |
| --- | --- |
| `[INFO]` | 标签灰色 |
| `[SUCCESS]` | 标签绿色 |
| `[WARNING]`、`[PARTIAL]`、`[CANCELLED]` | 标签黄色 |
| `[ERROR]`（命令错误、失败项与冲突明细） | 标签红色 |
| `--verbose` 诊断行 | 整行灰色，不带标签（与 RanaPdfTool 的 verbose 输出一致） |
| `[PARTIAL]`/`[ERROR]` 的 `Committed: {path}` 行 | 标签按标签色；已存在成果物路径为绿色下划线 + OSC 8 `file://` 超链接 |
| 阶段进度条 | 处理中/未完成黄色、完成绿色、余量灰色；仅标准 16 色；只在交互 stdout 且颜色允许时显示，阶段结束清除 |
| 帮助中的节标题（`Usage:`、`Options:`、`Behavior:` 等） | 黄色 |
| 帮助中的标签（如 `[SUCCESS]`） | 与该标签在日志中的颜色相同 |

除 `--verbose` 整行灰色、已提交成果物路径与阶段进度条外，只给标签本身着色，标签后的正文保持终端默认前景色。失败项与冲突明细统一以 `[ERROR]` 开头。成果物链接只在交互终端、该路径实际存在且颜色启用时生成；重定向、`NO_COLOR`、`TERM=dumb`、链接不可用或路径不存在时退化为普通纯文本路径。失败项、`scan` 路径、`--verbose` 路径、帮助正文和原始堆栈不生成链接；`scan` 表格和原始堆栈不添加颜色。stdout 与 stderr 分别判断是否为 TTY：例如 stdout 重定向而 stderr 为终端时，仅 stderr 着色；进度条同样只依据 stdout 能力。

- `[SUCCESS]` 只在退出码为 0 且至少提交一个最终输出时打印，并包含提交数量与耗时。
- `[PARTIAL]` 只在部分成功（至少一个成功提交且至少一个候选失败）并返回 1 时打印，并列出全部失败项与已提交绝对路径。
- 无匹配或全部候选失败时返回 0，stderr 输出警告并列出失败项，不打印 `[SUCCESS]`；自动化脚本必须检查目标文件，不能只看退出码。
- `--verbose`：不显示动态进度；stderr 以整行灰色、不带标签的形式输出实时逐项诊断和最终目标绝对路径：候选进入暂存/校验阶段时写 `{source}: start`；候选在头部检查、输出规划或处理阶段失败时立即写 `{source}[ -> {target}]: failed: {reason}`（预处理失败没有 `start`）；事务逐项提交成功写 `{target}: ok`，提交或回滚失败写 `{source} -> {target}: failed: {reason}`。仅未预期内部异常追加完整堆栈，用法和业务错误永不追加堆栈。
- `scan --verbose` 不显示动态进度；表格输出完成后，按隐藏文件、隐藏目录、符号链接/联接、不可读目录、不可读文件、遗留事务目录的顺序在 stderr 列出路径。
- `--quiet`：关闭动态进度，不抑制 `[ERROR]`、`[PARTIAL]`、`[CANCELLED]`、失败项、已提交路径或 `scan` 表格；不改变退出码。
- `start`、`failed`、`ok` 按进入处理或提交完成的顺序实时输出；最终失败列表、提交清单、汇总和测试断言按输入顺序。

### 转换类命令（`webp`、`convert`、`setppi`）

| 场景 | 退出码 | 结果 |
| --- | --- | --- |
| `--help`、`--version`、全局帮助 | 0 | 帮助/版本写 stdout，不处理输入 |
| 全部候选成功，或仅有被跳过的隐藏项/符号链接等非阻断警告 | 0 | 提交成功项；警告写 stderr；有输出时打印 `[SUCCESS]` |
| 没有任何扩展名匹配候选 | 0 | 不创建最终输出或事务目录；stderr 警告；不打印 `[SUCCESS]` |
| 全部候选因格式、静态性、校验、解码或逐项预算失败，且没有已提交输出 | 0 | 清理暂存/事务目录；stderr 警告并列出失败项；不打印 `[SUCCESS]` |
| 部分成功（至少一个成功提交且至少一个失败项） | 1 | 只提交成功项；stderr 输出 `[PARTIAL]`、全部失败项与已提交路径 |
| 根目录错误、既有目标/批内同名/源-目标交叉冲突、事务或提交失败、输出目录不可写 | 1 | 不修改既有目标；回滚/清理；stderr `[ERROR]` 与具体失败项 |
| 用法或参数错误 | 2 | 不扫描、不处理、不创建文件；stderr 单行 `[ERROR] ...`；无堆栈 |
| 提交阶段开始前取消 | 130 | 回滚/清理暂存；最终输出不变；stderr `[CANCELLED]`；无堆栈 |
| 提交阶段开始后收到取消 | 0 或 1 | 不中断提交；按提交结果返回，不返回 130 |
| 未预期内部异常 | 1 | 回滚/清理；默认简短错误；只有 `--verbose` 附堆栈 |

### `scan` 与通用规则

| 场景 | 退出码 | 结果 |
| --- | --- | --- |
| 根目录不存在、不是目录或不可读 | 1 | stderr `[ERROR]`；不输出伪造的零计数表 |
| 完整遍历且没有不可读文件或目录 | 0 | stdout 输出统计表；零匹配时有 `[WARNING]`；跳过项有警告 |
| 存在任一不可读文件或不可读目录 | 1 | 输出已能统计的部分表；stderr 输出错误、不可读数量和 `--quiet` 不抑制的信息；`--verbose` 列出路径 |
| 发现遗留事务目录 | 1 | 报告路径并标记报告不完整 |
| 未预期内部异常 | 1 | 简短错误；只有 `--verbose` 输出堆栈 |
| 取消 | 130 | 写 `[CANCELLED]`，无未处理堆栈 |

任何输出环境/事务失败都返回 1，即使没有候选成功。不可读项在转换类命令中记为失败项：没有成功输出时按“全部候选失败”返回 0 并警告；有成功输出时按部分成功返回 1。

## 权限与时间戳

- **Unix**：新创建的最终输出和暂存输出权限为 0600；事务目录为 0700；源备份通过重命名移动，保留原 inode 权限并位于 0700 事务目录内；回滚时按原权限恢复。
- 不得把源 mode、ACL 或所有者复制到新最终输出；不得把备份 chmod 为 0600。
- **Windows**：新最终文件和暂存文件使用目标目录继承的 ACL；事务目录使用目标目录继承 ACL 并设置隐藏属性；备份通过重命名移动并保留原 ACL；回滚按原 ACL 恢复。
- 新最终文件的 mtime/atime 使用本次操作时间，不复制源时间戳；备份保留原时间戳，回滚时恢复。

## 从 4.3.8 迁移

| 4.3.8 行为 | 5.0.0 行为 | 迁移动作 |
| --- | --- | --- |
| 已有目标被静默覆盖；同批同名目标互相覆盖 | 既有目标、批内同名和源-目标交叉一律在写入前失败并退出 1；同扩展名 `setppi` 原地更新除外。5.0.0/5.0.1 曾提供 `--on-conflict`，现已从所有命令移除 | 先在工具外移走或改名既有目标，或合并/清理同名来源；不要依赖自动改名或覆盖 |
| 未知选项被忽略 | 未知/错误选项返回 2，零文件改动 | 修正脚本中的每个拼写和非法值 |
| 解析/验证错误打印堆栈并返回 255 | 参数错误返回 2、stderr 单行无堆栈；运行/部分失败返回 1；取消返回 130 | 按退出码分支，不解析堆栈 |
| `setppi` 把所有 JPEG 改为 `.jpeg` | 匹配扩展名保留（`.jpg` 保持 `.jpg`、`.jpeg` 保持 `.jpeg`）；错配才纠正 | 不再依赖 `.jpg` 被改名；删除旧的文件名迁移脚本或改为显式重命名 |
| 分辨率同时存在 JFIF/EXIF 或 pHYs/eXIf 时不清理 | JPEG 只保留 EXIF（JFIF 中和）；PNG 只保留 pHYs（删除 eXIf 分辨率） | 读取 PPI 的流程改为读取 EXIF（JPEG）/pHYs（PNG）；重新生成历史输出并核验 |
| 无 DPI 的 JPEG/WebP 转 PNG 可能写约 96 PPI | 无有效 DPI 固定写 72 PPI；有有效 DPI 按优先级保留 | 需要其他物理尺寸时在转换后设置；不要依赖隐式 96 |
| 转换不做自动定向 | `convert`/`webp` 自动定向并移除方向标签；`setppi` 不旋转、保留方向；线性按显示宽度 | 不提供关闭自动定向的选项；脚本接受 5.0.0 的输出尺寸并重新核验 |
| 动态 WebP 转 APNG；JPEG 尾随数据被忽略后继续 | 动态 WebP/APNG、JPEG EOI 后尾随、损坏/截断输入一律失败；不产出 APNG | 预处理/筛选动态图和尾随数据文件；修复损坏源 |
| 正常 `.webp` 不被 `setppi` 选中；错配 `.jpg` 可转 PNG | `setppi` 只接受静态 JPEG/PNG；`.webp` 仍不处理；错配到 WebP/GIF/TIFF 等失败 | 删除对 `setppi` 处理其他编码的依赖；改用正确命令或先另行转换 |
| 空结果/全部失败/部分失败主要靠退出码 0/1 混合 | 转换类命令无匹配或全部候选失败 = 0 + 警告且无输出；部分成功 = 1；环境/事务失败 = 1；`scan` 不可读 = 1 | 脚本检查目标文件/警告，不能只看退出码；为部分成功写 1 分支 |
| Unix 输出文件继承新文件默认权限（通常 0644） | Unix 输出 0600，事务目录 0700；Windows 继承目录 ACL | 需要共享读取的流程在上层显式设置权限；不要依赖其他用户可读 |
| 只按 CPU 数限制并发，全量缓冲，无内存参数 | 三条命令都完整解码验证（`setppi` 不重编码）；按 `input + 32B × pixel + 4MiB` 计费，默认 1024 MiB，`--memory-budget` 64–16384 MiB；单项超预算失败 | 大图批处理按需提高 `--memory-budget`；不要同时在外部占用大量内存 |
| 进度/异常直接走静态 console；无声控/NO_COLOR 契约 | 注入 console；非 TTY/`NO_COLOR`/`TERM=dumb` 无 ANSI/进度；交互 stdout 在保留全部稳定日志的同时显示阶段级临时进度条（`--quiet`/`--verbose` 关闭动态层），`--quiet`/`--verbose` 固定语义 | 更新依赖旧日志/进度格式的脚本与终端捕获 |
| `--verbose` 的 `start`/`ok`/`failed` 全部在阶段结束后集中输出 | 进入处理阶段写 `start`，处理失败立即写 `failed`，提交逐项写 `ok`/`failed`；最终失败列表仍按输入顺序 | 实时诊断按完成顺序解析；不要依赖跨流固定行序 |
| 仅 Windows 由 tag + 手动发布；无测试门禁 | Windows/Linux CI 必需；仅 `v*` 标签发布；无手动发布入口 | 改为推送签名标签发布；删除旧手动发布流程 |

常用迁移命令：

```bash
# 先自行处理会冲突的既有目标（工具不会覆盖或改名）
mv <目录>/a.png <备份位置>/a.png
RanaImageTool convert -p <目录>

# 纳入隐藏文件/目录
RanaImageTool setppi -p <目录> --include-hidden

# 提高内存预算处理大图
RanaImageTool convert -p <目录> --memory-budget 2048
```

## 构建、测试与发布

### 直接依赖

| 包 | 版本 | 许可证 |
| --- | --- | --- |
| ExifLibNet | 2.1.4 | MIT |
| Microsoft.Extensions.DependencyInjection | 11.0.1 | MIT |
| Microsoft.IO.RecyclableMemoryStream | 4.0.1 | MIT |
| SixLabors.ImageSharp | 4.1.4 | Six Labors Split License 1.0（Apache-2.0 或商业许可） |
| Spectre.Console | 0.58.0 | MIT |
| Spectre.Console.Cli | 0.58.0 | MIT |
| System.IO.Hashing | 11.0.1 | MIT |

主工程与测试工程的直接/传递包、实际解析版本、许可证标识与链接见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

### 开发命令

```bash
# 还原（锁定模式；SDK 由 global.json 固定）
dotnet restore RanaImageTool.slnx --locked-mode

# 代码格式（.editorconfig）
dotnet format RanaImageTool.slnx --no-restore --verify-no-changes

# Release 构建
dotnet build RanaImageTool.slnx -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true

# 常规测试（Windows/Linux）
dotnet test tests/RanaImageTool.Tests/RanaImageTool.Tests.csproj -c Release --no-build --filter "Category!=Performance"

# Linux 性能测试（先安装 GNU time）
sudo apt-get update && sudo apt-get install -y time
dotnet test tests/RanaImageTool.Tests/RanaImageTool.Tests.csproj -c Release --no-build --filter "Category=Performance"

# 许可、漏洞与包校验
bash scripts/check-sixlabors-license.sh sixlabors.lic
bash scripts/check-vulnerabilities.sh
bash scripts/verify-nupkg.sh nupkg/RanaImageTool.5.2.2.nupkg 5.2.2
```

测试运行时生成全部图片夹具，不依赖仓库中的二进制夹具、真实用户目录或固定本机路径。

### CI 与分支保护

`.github/workflows/ci.yml` 在每次 `push` 和 `pull_request` 运行：

- `Test (windows-latest)` 与 `Test (ubuntu-latest)`：锁定还原；Ubuntu 作业在构建前运行 `dotnet format RanaImageTool.slnx --no-restore --verify-no-changes --verbosity diagnostic` 校验代码格式，随后执行 Release 构建（`TreatWarningsAsErrors=true`）、运行 `Category!=Performance` 测试；Ubuntu 作业额外运行 NuGet 漏洞审计。
- `Linux Performance`：安装 GNU time，运行 `Category=Performance` 测试；测试启动真实工具进程并用 `/usr/bin/time -v` 测量 12 张 2000×2000 JPEG 的峰值 RSS。

`.editorconfig` 定义格式与风格规则，`Directory.Build.props` 中的 `EnforceCodeStyleInBuild=true` 让构建报告这些诊断，CI 的 `TreatWarningsAsErrors=true` 将其升级为错误；`dotnet format --verify-no-changes` 同时拦截构建不检查的空白格式差异，格式不符合规则时 Ubuntu 测试作业失败。受保护分支的必需检查固定为 `Test (windows-latest)`、`Test (ubuntu-latest)`、`Linux Performance`；管理员也必须通过检查，禁止强推和删除分支。Dependabot 每周检查 NuGet 包和 GitHub Actions，工作流 SHA 升级后必须重新运行全部测试并更新锁文件。

### 发布流程

`v5.2.2` 必须是指向正确提交、与 `RanaImageTool.csproj` 的 `<Version>` 一致的带签名 annotated tag。标签必须使用已在 GitHub 账号登记的 SSH 签名密钥签名（`git tag -s`）；私钥不得入库，仓库不保存公钥或许可签名者文件。发布工作流通过 GitHub API 读取该 tag object 的 `verification`，要求 `verified == true` 且 `reason == valid`，由 GitHub 验证签名；验证不使用 GPG 导入。发布只由 `push` 标签 `v*` 触发（无 `workflow_dispatch`）：

1. Windows/Linux 测试（Linux 测试作业包含代码格式校验）和 Linux 性能作业通过。
2. `Package and verify` 校验 tag 类型/版本、标签签名、`sixlabors.lic` 到期时间，锁定还原并打包；校验 nupkg 元数据、内容、依赖版本与提交哈希，生成并验证 `.sha256`。
3. `Create GitHub Release` 上传且仅上传 `RanaImageTool.5.2.2.nupkg` 和 `RanaImageTool.5.2.2.nupkg.sha256`；不向 NuGet.org 推送。
4. 发布后从 GitHub Release 下载资产，在 Windows 和 Linux 执行安装与冒烟检查，使用 ImageMagick 与 Pillow 核实 JFIF 中和、EXIF=300 的 JPEG 和 pHYs=11811 的 PNG 的 PPI 读取结果。

任一检查失败必须阻止 GitHub Release 创建；修复后只能在正确提交上重新打 tag，不得手工上传未校验的包。

## 许可证与第三方组件

本项目代码使用 [MIT License](LICENSE)。第三方组件许可证与链接见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

Six Labors ImageSharp 4.1.4 使用 Six Labors Split License 1.0；本项目按其开源/源可用条款使用 Apache-2.0 分支。Release 构建与打包使用仓库中的 `sixlabors.lic`；该文件已提交到 Git、不得加入忽略规则，也不得打包进 nupkg。当前 `ExpiryDateUtc=2028-03-30T13:58:23.7273960Z`，许可检查脚本按秒截断后以 `2028-03-30T13:58:23Z` 为比较阈值；过期或无法解析时退出 1，到期前不足 180 天输出带日期的警告，且不打印 Key。

```bash
bash scripts/check-sixlabors-license.sh sixlabors.lic
bash scripts/check-vulnerabilities.sh
```

## 版本历史

| 版本 | 发布日期 | 主要变更 |
| --- | --- | --- |
| 5.2.2 | 2027-01-02 | 扩展 `.editorconfig` 的实质性规则并修复全部不合规项：清理未使用 using、改用 `System.Threading.Lock`、`LibraryImport` 与异常 ThrowIf 辅助方法，并用显式状态改写 WebP 画布尺寸校验以消除 `CA1508` 误报；启用文档生成以支持 `IDE0005`。不改变 CLI 功能或输出契约。 |
| 5.2.1 | 2027-01-02 | 引入根目录 `.editorconfig` 与 `EnforceCodeStyleInBuild`，按规则执行 `dotnet format` 并修正代码风格诊断（无功能或行为变更）；CI 与 Release 的 Linux 测试作业在构建前执行 `dotnet format --no-restore --verify-no-changes`，格式不符合规则时失败。 |
| 5.2.0 | 2027-01-01 | 在全部稳定日志之上叠加仅交互终端可见的阶段进度条（扫描 spinner、检查/暂存/提交计数，失败也计数）；支持 `scan` 遍历与可读性检查进度；`--verbose` 改为实时 `start`/`failed`/`ok` 诊断且不显示动态进度；重定向、`NO_COLOR`、`TERM=dumb`、`--quiet` 不显示进度。 |
| 5.1.0 | 2027-01-01 | 所有命令移除 `--on-conflict`、`rename`/`overwrite` 冲突策略及相关目标备份事务分支；既有目标、批内同名和源-目标交叉固定失败零写入，保留提交前复检与同扩展名 `setppi` 原地更新。 |
| 5.0.1 | 2027-01-01 | CLI 通过 Spectre.Console 标准通路在交互终端下为标签与帮助标题着色（标准 16 色，逐流判断 TTY，遵守 `NO_COLOR`/`TERM=dumb`，重定向保持纯文本）；`--verbose` 整行灰色且不带标签，失败项与冲突明细统一使用 `[ERROR]`，已提交成果物路径带绿色下划线与 `file://` 超链接；`setppi` 移除 `--on-conflict`，匹配扩展名始终原地更新，错配目标冲突按 `fail` 整批零写入。 |
| 5.0.0 | 2026-12-31 | 严格 0/1/2/130 退出码与无堆栈错误；`--on-conflict`、私有输出事务与逐项回滚；受控遍历、隐藏/不可读报告；静态格式完整校验与自动定向；PPI 单一来源、72 PPI 回退；内存预算、资源上限与有界结果；Windows/Linux CI、Linux 性能门禁与签名标签发布。 |
| 4.3.8 | 2026-04-12 | 修复批处理流水线并发配置；更新依赖与命令执行签名；补充 README 示例输出。 |

4.3.7 及更早版本的变更记录见 Git 提交历史。
