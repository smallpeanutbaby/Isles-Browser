## 变更说明 / Summary

<!-- 请简述本次 Pull Request 的目标与实现内容 / Briefly describe the goal and changes in this PR. -->

- 

## 关联 Issue / Related Issue

<!-- 如适用请填写 Fixes #123 / Closes #123 -->

- Fixes #

## 变更类型 / Type of Change

- [ ] Bug 修复 / Bug fix
- [ ] 新功能 / New feature
- [ ] 内核补丁或构建脚本 / Kernel patch or build script
- [ ] 文档或双语词条 / Documentation or localization (`zh-CN` / `en-US`)
- [ ] 重构或测试 / Refactoring or tests

## 提交前自检 / Pre-Submission Checklist

（以下为核心本地检查；CI 还会额外执行 Desktop/CLI 标准与 NativeAOT 发布、PowerShell AST、`automation/` 与 `sdk/` 语法检查以及 `ubuntu-latest` / `macos-15-intel` 跨平台测试矩阵）

- [ ] 外部贡献者已从个人 Fork 仓库的独立功能分支提交 Pull Request（仓库维护者可直接推送 `main`）
- [ ] `dotnet restore IslesBrowser.sln --locked-mode` 与 `dotnet format IslesBrowser.sln --verify-no-changes --no-restore` 全部通过
- [ ] `dotnet build IslesBrowser.sln --configuration Release --no-restore` 0 警告、0 错误
- [ ] `dotnet test IslesBrowser.sln --configuration Release --no-build` 全部适用测试通过（含 Node.js ≥ 22 环境）
- [ ] `powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1` 输出 `OK: consistent`
- [ ] 若修改了桌面端文案，已同步更新 `zh-CN.json` 与 `en-US.json` 且占位符完全一致
- [ ] 若修改了内核补丁，未触碰 `kernel/patches/fury/`、未引入 AGPL/GPL 代码、未启用 `bundle_widevine_cdm`
- [ ] 若涉及 UI 改动，已附上变更后的截图说明
