---
schema_version: 2
project_id: "e7e6c1f6-a1b2-3d81-afcb-ba66b23568b8"
maintenance_status: maintained
last_reviewed: "2026-12-19"
---

## 维护状态记录

PigLauncher 持续维护中。当前[公开预览版](https://github.com/xcy1221/PigLauncher/releases/tag/v0.1.0-preview.4)与仓库 [VERSION](VERSION) 均为 [0.1.0-preview.4](releases/0.1.0-preview.4.md)。

preview.4 已接入 C++ 原生入口、独立的 `.piglauncher/` 本地配置和[跨目录复制](README.md#配置迁移与目录布局)。候选包 `20261219-223948` 在 Win Docker 通过 76 项功能检查、5 项游戏目录确认检查和标准版启动检查，详见[实测结果](VALIDATION.md#当前开发构建)。本地批量复制和校验支持有限并行，耗时对比及测试条件见[实例迁移性能](VALIDATION.md#2026-12-18-实例迁移性能)。[发布核验](VALIDATION.md#010-preview4-构建记录)已完成。

启动器和 API 接入持续维护。CurseForge 受限文件已按[下载策略](RESOURCE-DOWNLOAD.md)引导用户前往官网手动补齐。

后续重点是迁入实例的完整游戏启动、跨盘数据保护和系统运行库识别。详见[开发路线](ROADMAP.md)和[验证范围](VALIDATION.md)。维护状态独立于功能完成度和发布状态。
