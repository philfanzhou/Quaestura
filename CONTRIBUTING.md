# Quaestura 贡献指南

请聚焦本次任务，除非明确要求破坏性变更，否则保持公开契约兼容。项目文档、Issue 和 PR 的标题与正文、评论、评审、讨论和提交说明均用中文。保留代码标识符、命令、协议字段、日志和引用原文。

## 开发流程

1. 所有变更通过 PR 合入 `main`，禁止直接推送。
2. 构建并测试解决方案和管理端。
3. 行为变化时，新增或更新测试，同步文档和配置示例。
4. 在 PR 中说明问题、解决方式、兼容性影响和实际验证结果。

```bash
dotnet build src/Quaestura.sln --configuration Release
dotnet test src/Quaestura.sln --configuration Release --no-build
cd frontend && npm ci && npm run build
```

构建容器镜像需要 Docker。

## 提交与 PR

使用仓库的 Issue 和 PR 模板。提交说明和 PR 标题采用 [Conventional Commits](https://www.conventionalcommits.org/) 格式，保留类型前缀，描述用中文，例如 `feat: 支持按标签筛选试题`。如果标题无法说明变更原因，请在正文中补充。

## 数据库变更

数据结构变更须在 `src/Database/Migrations` 中提供经过审阅的 EF Core 迁移。保留现有迁移标识。

## 安全

请按[安全政策](SECURITY.md)私下报告漏洞，禁止在公开 Issue 中披露。测试、日志、截图和 PR 中不得出现真实密钥。
