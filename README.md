# Dongnipp

面向懂你教育平台的个人复习工具，包含一个可复用的 .NET SDK 和一个开箱即用的命令行宿主（CLI）。

版本：0.1.0（初始版本）

## 功能概览

- 登录平台、查看学生/家长角色、切换角色；
- 查询某次考试的总分、各科得分、班级与年级排名；
- 导出三表 Excel 成绩单（成绩总览、分类得分、逐题明细）；
- 对照“我的答案 / 标准答案”生成错题本，支持 HTML 与 Word；
- 生成收录全部题目的习题集 HTML，错题单独标记；
- 按学科还原原卷与参考答案 Word，含小题分组、选项排版与内嵌配图；
- 题目缓存、断点续传、失败自动重试、备份导入导出；联网失败时可选择本地缓存考试离线排版；
- 题干配图本地下载并内嵌；LaTeX 公式在 Word 中转为可编辑的原生公式（OMML）。

## 仓库结构

```text
Dongnipp.csproj          SDK 类库：登录、账号、考试、题目数据模型
DongnippSDK.cs           平台接口封装与数据解析
Dongnipp-CLI/            命令行宿主与全部导出功能
  ├─ Program.cs          命令解析与入口
  ├─ StudentApi.cs       逐题接口与请求封装
  ├─ FetchPacer.cs       串行限速、随机抖动、指数退避重试
  ├─ FetchCache.cs       本地题目缓存、导入导出与断点续传
  ├─ GroupBuilder.cs     材料题/小问聚合与去重
  ├─ WordExporter.cs     DOCX 排版、选项、图片与 OMML 公式
  ├─ Wrong.cs            错题本 / 习题集 HTML 渲染
  └─ ScoreWorkbook.cs    Excel 成绩单
build-exe.sh             Linux / macOS 交叉打包脚本
build-exe.ps1            Windows 打包脚本
```

## 快速开始：命令行版本

不需要写代码时，直接使用打包好的 `Dongnipp.exe`：双击进入中文交互菜单，或在命令行中传入参数。

```text
Dongnipp.exe login
Dongnipp.exe report --exam 1
Dongnipp.exe export --exam 1 --out 成绩单.xlsx
Dongnipp.exe wrong --exam 1 --detail --out 错题本.html
Dongnipp.exe wrong --exam 1 --all --book --detail --format html --out 习题集.html
Dongnipp.exe paper --exam 1 --course 数学 --out 数学原卷.docx
Dongnipp.exe cache export backup.json
```

完整命令、参数与说明见 [Dongnipp-CLI/README.md](Dongnipp-CLI/README.md)。

## 从源码构建

需要安装 .NET 10 SDK。

```bash
# Linux / macOS
./build-exe.sh

# Windows
powershell -ExecutionPolicy Bypass -File .\build-exe.ps1
```

产物位于 `dist/win-x64/Dongnipp.exe`，为自包含单文件，目标电脑无需另行安装 .NET 运行时。

也可以直接编译运行：

```bash
dotnet run --project Dongnipp-CLI/Dongnipp.CLI.csproj
```

## 持续打包（GitHub Actions）

工作流位于 `.github/workflows/build.yml`：

- 推送到 `main`、`master` 或 `feat/**` 分支，或手动运行时自动恢复依赖、编译并打包；
- CLI 产物矩阵：`win-x64`、`linux-x64`、`osx-arm64` 自包含包；
- 同时生成 SDK NuGet 包与排除 `bin/obj/dist/.git` 的源码压缩包；
- 推送 `v*` 标签时，把上述产物归档到对应 GitHub Release。

## 作为 SDK 引用

SDK 封装了登录、角色、考试、成绩与题目明细等基础能力，可在自己的 .NET 项目中复用缓存、聚合与渲染逻辑之外的数据层。

```csharp
using LCX.Dongnipp.SDK;

var user = await DongnippSDK.DongniUser.Login(accountName, password);
Console.WriteLine($"你好，{user.NickName}");
```

## 隐私与使用边界

- 本地会话只保存登录令牌，不保存明文密码；令牌等同于密码，请勿分享会话文件或提交到仓库；
- 本工具仅用于查询本人或已授权子女的成绩与复习资料；
- 请遵守学校与懂你教育平台的使用条款，不要用于商业用途；
- 因违规使用、账号共享或平台规则变更造成的后果由使用者自行承担。

## 许可证

本项目采用 [MIT License](LICENSE.txt)。

Copyright © 2026 刘晨翔（LCX）

项目署名：LCX（刘晨翔）
