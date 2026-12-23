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

- [ ] 已从个人 Fork 仓库的独立功能分支提交 Pull Request（禁止直接推送 `main`）
- [ ] `dotnet build IslesBrowser.sln --configuration Release` 0 警告、0 错误
- [ ] `dotnet test IslesBrowser.sln --configuration Release --no-build` 全部测试通过
- [ ] `powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1` 输出 `OK: consistent`
- [ ] 若修改了桌面端文案，已同步更新 `zh-CN.json` 与 `en-US.json` 且占位符完全一致
- [ ] 若修改了内核补丁，未触碰 `kernel/patches/fury/`、未引入 AGPL/GPL 代码、未启用 `bundle_widevine_cdm`
- [ ] 若涉及 UI 改动，已附上变更后的截图说明
