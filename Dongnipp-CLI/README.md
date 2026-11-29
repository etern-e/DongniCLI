# Dongnipp CLI

懂你教育平台的命令行宿主：登录后查询成绩与排名，导出错题本、习题集、原卷答案与成绩单。

版本：0.1.0（初始版本）

打包产物为 Windows x64 自包含单文件 `Dongnipp.exe`，目标电脑无需安装 .NET 运行时。

## 启动方式

- **双击 `Dongnipp.exe`**：进入中文交互菜单，按提示选择即可，不用记命令；
- **命令行调用**：`Dongnipp.exe <命令> [选项]`。

首次使用先登录：

```text
Dongnipp.exe login
```

登录后会话保存在本地，下次直接查询即可。

## 交互菜单

| 序号 | 功能 |
| --- | --- |
| 1 | 账号信息 |
| 2 | 角色列表与切换 |
| 3 | 考试列表 |
| 4 | 查看成绩报表 |
| 5 | 错题清单（控制台） |
| 6 | 导出错题本（HTML） |
| 7 | 导出错题本（Word） |
| 8 | 导出习题集（HTML，全部题目） |
| 9 | 导出成绩单（Excel） |
| 10 | 导出原卷与答案（Word，按学科） |
| 11 | 重新登录 |
| 12 | 缓存管理（查看 / 备份导出 / 导入恢复 / 清空） |
| 13 | 注销并退出 |

## 命令一览

| 命令 | 作用 |
| --- | --- |
| `login` | 登录并保存令牌；支持 `--account` / `--password` 免交互 |
| `whoami` | 显示当前用户、接口节点、会话时间；`--verify` 校验令牌 |
| `roles` | 列出学生 / 家长角色及 RoleSort |
| `use <RoleSort>` | 切换默认角色 |
| `exams` | 列出考试，`--all` 全部、`--limit n` 限制条数 |
| `report` | 总分、各科得分、班级 / 年级排名 |
| `export` | 同 `report`，默认导出 Excel 工作簿 |
| `wrong` | 错题清单；支持 HTML / Word 错题本与习题集导出 |
| `paper` | 按学科导出原卷与参考答案 Word |
| `cache` | 题目缓存：`status` / `clear` / `export` / `import` |
| `logout` | 注销服务器令牌并删除本地会话 |
| `about` | 版本与项目信息 |
| `help` | 显示帮助 |

## 常用参数

### 成绩报表 `report` / `export`

- `--exam <序号|ExamId>`：指定考试，缺省最近一次；
- `--course <名称|ID>`：只查指定科目，逗号分隔多选；
- `--format table|md|json|xlsx`：输出格式；`xlsx` 生成成绩总览、分类得分、逐题明细三张表；
- `--out <路径>`：导出文件路径，缺省自动命名；
- `--json`：直接输出 JSON，便于脚本处理。

### 错题本 / 习题集 `wrong`

- `--exam <序号|ExamId>`：指定考试；
- `--course <名称|ID>`：只导出指定科目；
- `--all`：连做对的题一起列出；
- `--book`：生成习题集（自动包含 `--all`），HTML 中错题带“错”标记；
- `--detail`：抓取题干、材料、选项、标准答案与解析；
- `--limit n`：限制抓取题数；
- `--format table|html|docx` 与 `--out <路径>`：选择输出格式与路径。

示例：

```text
Dongnipp.exe wrong --exam 1 --course 数学,英语 --detail --out 错题本.html
Dongnipp.exe wrong --exam 1 --all --book --detail --format html --out 习题集.html
Dongnipp.exe wrong --exam 1 --out 错题本.docx
```

### 原卷与答案 `paper`

- `--exam <序号|ExamId>`：指定考试；
- `--course <名称|ID>`：指定学科，缺省全部；
- `--out <目录|文件>`：导出目录；单科时也可直接给原卷文件名；
- `--bare-answers`：答案卷只列答案与解析，不重复题干。

每个学科输出两份 Word：原卷（题干与选项，供重新作答）和参考答案（含答案与解析）。

```text
Dongnipp.exe paper --exam 1 --course 数学 --out 数学原卷.docx
Dongnipp.exe paper --exam 1 --course 数学,英语 --out 原卷答案 --bare-answers
```

### 题目缓存 `cache`

```text
Dongnipp.exe cache status
Dongnipp.exe cache export backup.json
Dongnipp.exe cache import backup.json --overwrite
Dongnipp.exe cache clear
```

- 缓存按 `考试 + 科目 + 试卷 + 题号` 保存题目明细、获取时间、完成状态与版本；
- 重新打开后只请求缺失、失败或未完成的题目；
- 联网或鉴权失败时，命令会列出本地已有完整题目的考试，可选择缓存考试离线生成错题本、习题集或原卷答案；离线模式只保留题干、答案与解析，作答和得分不可复用；
- 导入备份后可继续断点续传；`--overwrite` 为覆盖合并，缺省只补缺失项。

缓存位置：

- Windows：`%LOCALAPPDATA%\Dongnipp\cache\questions.json`
- Linux / macOS：`~/.config/dongnipp/cache/questions.json`
- 可用 `--cache-dir <目录>` 覆盖；环境变量 `DONGNIPP_HOME` 可整体迁移数据目录。

### 网页 A4 打印

错题本 / 习题集 HTML 的“生成 A4 卷”弹窗除版式、卷型外，还可选择：

- **打印字体**：宋体衬线、黑体无衬线、楷体、仿宋、微软雅黑；
- **打印字号**：9 / 10 / 11 / 12 pt；
- 选择只作用于打印窗口，不改变屏幕显示样式。

Word 试卷与答案中，数学上下文里的独立变量（如 `x`、`k`、`f`、希腊字母）自动用斜体；数字、运算符、括号保持正体，英文单词与冠词不斜体。

### 抓取控制

- `--interval <ms>`：请求间隔，默认 900ms，另有 ±25% 随机抖动；
- `--retries <n>`：单题失败最多重试次数，默认 5 次，指数退避；
- `--no-cache`：不读不写缓存，强制重新抓取。

## 构建

需要 .NET 10 SDK。

```powershell
# Windows
powershell -ExecutionPolicy Bypass -File .\build-exe.ps1
```

```bash
# Linux / macOS 交叉编译
./build-exe.sh
```

产物位于 `dist/win-x64/Dongnipp.exe`。

## 注意事项

- 会话文件中的令牌等同于密码，不要分享或提交到仓库；
- 查询走平台官方接口，请遵守学校与平台使用条款；
- 令牌过期后重新 `login` 即可；
- exe 未做数字签名，首次运行若出现 SmartScreen，选择“更多信息 → 仍要运行”；
- 个别精简版 Windows 若提示缺少 `VCRUNTIME140.dll`，安装微软 VC++ 运行库即可。

---

CLI 宿主与打包脚本：LCX（刘晨翔）
