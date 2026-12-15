# Runbook: 凭据主密钥(Credentials__MasterKey)与静态加密

> module-review 2026-12 · S03。适用对象:Forrest(唯一有真实库与真实密钥的人)。
> 结论先行:**主密钥丢了,所有已保存的 LLM / 备考搜索 / Azure Speech 密钥都读不出来,只能让用户重新填。主密钥必须有备份。**

## 1. 它是什么

- 所有用户凭据(`ai_settings.ApiKey`、`prep_source_settings.SearchApiKey`、`speech_settings.KeyCipher`)在写库前用 **AES-256-GCM** 加密,存储格式 `v1:` + base64(nonce ‖ 密文 ‖ tag)。
- 加解密只发生在 **AiGateway** 服务里。其他服务(Assessment 等)通过服务账号调用内部凭据端点取明文,从不直接读库。
- 主密钥来自环境变量 `Credentials__MasterKey`(base64,解码后 32 字节),由 `.env` 提供,**不入库、不进日志**。

## 2. 生成

```bash
openssl rand -base64 32
```

把输出写进仓库根目录的 `.env`(已被 `.gitignore` 排除):

```
Credentials__MasterKey=<上面的输出>
```

缺失时 AiGateway **启动即失败**(fail-fast),错误信息会提示生成方法。仅 Development 且显式设置 `Credentials__AllowDevKey=true` 时才会用派生的开发密钥(CI 与本机测试用;**真实数据不得使用**)。

## 2.5 启动迁移开关(默认关闭)

- `Migrations__S03SpeechEnabled`(默认 `false`):控制 S03 结构迁移(建 `aigateway.speech_settings` 并从 `assessment.speech_settings` 复制)。
- 开关只对**还有旧语音密钥的库**起作用:`assessment.speech_settings` 里有行且开关为 `false` 时,AiGateway 启动只迁到 S03 之前的版本,**不建表、不复制**;此时语音凭据接口不可用。
- 没有旧数据(全新安装、旧表不存在或为空)时,无论开关如何都直接建表(2026-12-14 修复全新安装语音设置 500)。
- 为 `true` 时才执行 S03 迁移。真实库(5432)上设为 `true` 前必须先 `scripts/backup-real-db.sh` 备份并获得 Forrest 确认。
- 库里已记录 S03 历史后,即使开关为 `false` 也会照常全量迁移(不会回滚)。
- 第 4 节的静态加密改写,只在 S03 结构已就绪时执行。

## 3. 备份(必做)

1. 把 `Credentials__MasterKey` 的值存进 **密码管理器**(条目名建议:`your-interview credentials master key`),与 `.env` 分开保存。
2. 不要把它粘贴到聊天、工单、PR、证据文件或截图里。
3. 每次轮换或重新生成后,立即更新密码管理器里的条目,并在台账里登记时间。
4. 验证备份可用的办法(不需要解密任何用户数据):在密码管理器里复制该值,确认 base64 解码后是 32 字节:
   ```bash
   printf '%s' '<粘贴的值>' | base64 -D | wc -c   # 应输出 32
   ```

## 4. 数据迁移:把旧明文改写为密文(一次性,默认关闭)

启用 `Credentials__ReencryptOnStartup=true` 后,AiGateway 启动时会把仍是旧明文的行改写为 `v1:` 密文,并在日志里打印**计数**(不含密钥内容)。幂等:第二次启动改写 0 行。

**真实库(端口 5432)执行前必须完成以下步骤,并得到 Forrest 的明确同意:**

1. 在测试库(5434)上跑通:启动、改写、再启动计数为 0。
2. 备份真实库:
   ```bash
   scripts/backup-real-db.sh
   ```
   输出写到仓库**外**的 `../recordings/db-backups/yourinterview-<时间戳>.dump`。确认文件存在且大小合理。
3. 确认 `Credentials__MasterKey` 已在密码管理器中备份(第 3 节)。
4. Forrest 同意后,在 `.env` 中设置 `Credentials__ReencryptOnStartup=true`,重启 aigateway 容器。
5. 查看日志中的计数行:`凭据静态加密迁移完成:LLM n 行,搜索 n 行,语音 n 行`。
6. **立即**把 `Credentials__ReencryptOnStartup` 改回 `false` 并重启。开关只用一次。

回滚:若发现问题,恢复备份 dump(`pg_restore`),并保证使用的主密钥与写入密文时一致。

## 5. 轮换(暂未实现,记录在案)

keyring 结构已预留(`CredentialCipher` 按版本号 `v1`/`v2` 解密),但当前只有 `v1` 一把密钥。轮换需要:新增 `v2` 密钥、把写入版本切到 `v2`、用一次性任务把 `v1` 行改写为 `v2`。该任务未实现,需单独立项。

## 6. 与 Assessment 旧表的关系

语音凭据在 S03 迁移时从 `assessment.speech_settings` 复制到 `aigateway.speech_settings`(迁移 `S03_SpeechSettingsAndEncryption`,使用 `IF` 守卫,只在同库存在两个 schema 时执行)。**旧表暂不删除**:需先确认 AiGateway 已读取全部行,下一版本再删除。删除为后续步骤,不在本次范围内。

## 7. 真实库上执行迁移前的确认清单

- [ ] 测试库通过(5434):迁移 + 改写 + 计数 0
- [ ] `scripts/backup-real-db.sh` 已执行,备份文件存在
- [ ] 主密钥已在密码管理器备份
- [ ] Forrest 已书面同意(台账登记)
