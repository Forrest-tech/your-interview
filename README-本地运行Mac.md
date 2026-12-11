# Your Interview — 本地运行指南(Mac,全容器版)

给 Forrest 的机器:MacBook Pro 13" Mid 2014 / macOS Big Sur。

整套后端(数据库 + 消息队列 + 7 个微服务 + 网关)全部跑在 Docker 里,
一条命令起全套。前端在宿主机跑(改代码热重载更顺手)。

## 一、需要装什么

1. Docker Desktop for Mac
   https://www.docker.com/products/docker-desktop
   装完打开,确认状态栏图标是运行中。验证:`docker info` 能返回信息。

2. Node.js 18 或 20(只为跑前端)
   `brew install node@20`
   验证:`node -v`

就这么两个。不需要装 .NET SDK,不需要装 PostgreSQL 或 RabbitMQ——全在容器里。

注意:Docker Desktop 在 2014 款双核 i5 上启动会慢,耐心等一两分钟。
首次构建镜像会更久(要下 SDK 镜像 + 还原 NuGet 包 + 构建 8 个项目),
大概 10-20 分钟,取决于网速。之后就快了。

## 二、把代码拿到本地

```bash
cd ~
git clone <仓库地址> your-interview
cd your-interview
```

## 三、配置本地密钥(必经步骤)

仓库里不含任何真实密钥(密钥都在 `.env` 和你本地的 `appsettings.Development.json` 里,
已被 gitignore,不会提交)。所以 clone 之后第一件事是配自己的密钥:

```bash
bash tools/setup-secrets.sh   # 本地脚本,不进仓库(见 Mac ~/.openclaw/dev/your-interview/tools/)
```

这个脚本会在仓库根创建 `.env`,并在 `src/Analysis.Worker/` 创建
`appsettings.Development.json`(都是从 `.example` 模板复制的)。
然后编辑这两个文件,把 `REPLACE_WITH_*` 换成真值:

`.env`(Docker 路线用,compose 会自动读取):

```
AZURE_SPEECH_KEY=<Azure 门户 → Speech 资源 → 密钥1>
AZURE_SPEECH_REGION=canadacentral
SERVICE_ACCOUNT_EMAIL=service.analysis@your-interview.local
SERVICE_ACCOUNT_PASSWORD=<自定义一个强密码>
JWT_SIGNING_KEY=<openssl rand -base64 48 生成>
ADMIN_PASSWORD=<自定义管理员密码>
```

`src/Analysis.Worker/appsettings.Development.json`(不开 Docker、直接 dotnet run 时用):

```
AzureSpeech.Key            = 同上 Azure key
ServiceAccount.Password    = 同上服务账号密码
Storage.RootDirectory      = 本机仓库绝对路径
```

两个文件里的 Azure key 与服务账号密码要保持一致(一个是容器用,一个是本机用)。

检查有没有漏填:

```bash
grep -rn REPLACE_WITH .env src/Analysis.Worker/appsettings.Development.json
```

输出为空就说明配好了。

### 凭据主密钥（必须备份）

`.env` 里的 `Credentials__MasterKey` 用于加密所有用户保存的 LLM / 搜索 / 语音密钥。
生成：`openssl rand -base64 32`，写入 `.env`。**丢失即所有已保存密钥不可读**，请同时存入密码管理器。
完整备份与一次性迁移流程见 `docs/plans/2026-12-module-review/runbooks/credential-master-key.md`。

## 三点五、一条命令起全套(推荐)

起环境的正确顺序是:**起容器 → 等数据库真能连 → 建 schema → 跑迁移 → 起后自检**。
少了任何一步,都可能得到"页面能开但 API 全 500"这种假成功 —— 界面看着正常,
但每个接口都在报错,而从界面上完全看不出病根在哪。

所以别再手工拼命令了,直接用:

```bash
./scripts/dev-up.sh
```

它会依次做完上面五步,最后打印一份**起后自检报告**(哪个没活一眼可见),
没全绿就以非零退出码退出(可被编排/CI 当门禁用)。

只想看当前状态(不重起),单独跑自检:

```bash
scripts/dev-doctor.sh
```

### 常见坑

1. **Docker 没开** —— 这是最常见的坑。Docker Desktop 没运行时,compose 命令本身
   才失败;而如果是数据库没就绪就起了服务,界面表现为"接口全 500",
   报错信息完全指不到 Docker 上。`dev-up.sh` 会在第一步就明确拦下并提示。
2. **宿主 5432 端口被占** —— compose 现在自带 PostgreSQL 并发布到 5432。
   若你本机已有 PostgreSQL 在用,改 `docker-compose.yml` 里 postgres 的端口映射即可。
3. **没填 .env** —— 没有 `.env` 时 `dev-up.sh` 会从 `.env.example` 复制一份并停下来
   提示你先填,不会带着空密钥硬跑(六个服务共用的 `JWT_SIGNING_KEY` 必须一致,
   否则 Identity 签的令牌其它服务验不过)。
4. **首次构建慢** —— 要下 SDK 镜像 + 还原 NuGet 包 + 构建 8 个项目,10-20 分钟属正常。
5. **前端不在这条命令里** —— 前端在宿主机跑(热重载顺手),起来后另开一个终端:
   `cd web && npm start`。

## 四、起后端(Docker 路线,推荐)

```bash
cd ~/your-interview
docker compose up -d --build
```

这条命令会构建 9 个镜像并启动全部容器(数据库 + 消息队列 + 7 微服务 + 网关
+ 分析 Worker)。等它返回后看状态:

```bash
docker compose ps
```

期望 10 个容器全 running / healthy。首次启动时各服务会自动建表播种,
头一两分钟日志有重连属正常。

验证后端通了:

```bash
curl http://localhost:5200/api/gateway/info
```

## 五、起前端

另开一个终端:

```bash
cd ~/your-interview/web
npm install     # 首次需要
npm start
```

浏览器打开 http://localhost:4200

登录用 `.env` 里 `ADMIN_PASSWORD` 配合 `admin@your-interview.local`。

## 五点五、录音文件存在本机哪里

默认:仓库**同级**的 `recordings/`(仓库在 `~/dev/your-interview`,录音就在 `~/dev/recordings`),
按服务分目录 —— 练习录音在 `~/dev/recordings/assessment/`,结构:

```
recordings/assessment/{用户ID前8位}/{yyyy}/{MM}/{录音ID}.webm
```

想换地方(例如放到"文稿"里),两种办法任选:

- **界面里改**(推荐):我的账户 → 偏好设置 → "录音存储位置",填 Mac 上的绝对路径,
  例如 `/Users/你的用户名/Documents/your-interview/recordings`;页面会给出要复制到 `.env` 的配置。
- **直接改配置**:在 `.env` 里写 `RECORDINGS_HOST_DIR=/Users/你的用户名/Documents/your-interview/recordings`,
  然后 `docker compose up -d --force-recreate assessment`。

⚠️ 换目录后,**先在 Mac 上把原录音文件夹搬到新位置**,否则旧录音会随旧挂载一起"看不见"
(数据库记录的相对路径不变,搬文件本身不需要改任何数据)。

## 六、常用命令

```bash
docker compose up -d --build     # 起(改了代码要重新 build)
docker compose ps                # 看状态
docker compose logs -f gateway   # 实时看某个服务日志
docker compose logs -f identity  # 换服务名即可
docker compose restart jobs      # 重启单个服务
docker compose down              # 停全部(数据保留)
docker compose down -v           # 停并清空数据(彻底重来)
bash tools/setup-secrets.sh      # 生成/重建本地密钥文件(本地脚本,不进仓库)
```

改后端代码后要重新构建对应服务:

```bash
docker compose up -d --build jobs
```

## 七、出问题怎么办

先看日志,九成问题都在日志里:

```bash
docker compose logs --tail 100 <服务名>
```

容器起不来 / unhealthy —— 看是不是数据库还没好。`docker compose ps` 里
postgres 和 rabbitmq 必须是 healthy,其他服务才等得到。

端口被占 —— 5200 / 5433 / 5672 / 15672 有一个被别的程序占了。

`lsof -i :5200` 查是谁,关掉它或者改 docker-compose.yml 里的映射端口。

数据乱了想重来 —— `docker compose down -v` 然后重新 up(会清空数据)。

构建时内存不够 / 卡死 —— 这台机器 16GB,Docker Desktop 默认可能只给 2GB。
打开 Docker Desktop → Settings → Resources,把 Memory 调到 6-8GB。
这是全容器方案在 2014 机器上最可能踩的坑。

想省资源,可以只起需要的部分:

```bash
docker compose up -d postgres rabbitmq identity jobs gateway
```

## 八、方案说明

全容器:数据库、消息队列、微服务都在 Docker 里,环境完全一致,
你 Mac 上不需要装 .NET、PG、RabbitMQ 任何东西。

前端不在容器里。开发时前端热重载很重要,放宿主机跑体验最好,
前端通过 localhost:5200 访问容器里的网关(web/proxy.conf.json 已配好)。

服务之间走 Docker 内部网络(用服务名当主机名),不经过宿主机端口;
只有网关把 5200 暴露出来给前端用,5433 / 5672 / 15672 也暴露了方便你用
本机客户端连进去排查。
