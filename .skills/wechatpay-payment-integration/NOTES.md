# 微信支付 Skill（本地镜像说明）

本轮按用户要求接入官方 skill：
<https://github.com/wechatpay-apiv3/wechatpay-skills>

## 为什么是镜像而不是原样克隆

`npx skills add https://github.com/wechatpay-apiv3/wechatpay-skills --yes` **失败**：

```
fatal: unable to access 'https://github.com/...': Failed to connect to github.com:443
```

本机 shell 的出网情况（实测）：

| 主机 | 可达 |
| --- | --- |
| `github.com` | ❌ 不可达 |
| `registry.npmjs.org` | ✅ 可达 |
| `api.mch.weixin.qq.com` | ✅ **可达（真正要紧的那个）** |

harness 的 `web_fetch` 能到 GitHub，所以官方内容是我逐份取下来核对过的，
不是凭记忆写的。等这台机器能访问 github 时，用官方命令重装即可得到完整知识库
（`assets/微信支付官网文档/` 那份量很大，本轮只取了与接入直接相关的几份）。

## 已核对并记录下来的官方约束

### 写代码前必须确认（SKILL.md「编码意图」）

- 微信支付产品、商户角色、API 版本、验签方式——**必须有明确结论并经用户确认**，
  不得静默使用未经确认的结论
- 改动范围同样要确认

### 付款码支付（被扫）的正确流程

来源：`references/流程规则与测试用例/付款码支付-状态不明须查单并撤销/规则.json`

1. 付款码支付返回系统错误、或由于网络原因（超时、断开）没收到应答时，**先查单**
2. 查单也返回系统错误 / 没应答时，**再查**
3. 45 秒内查单结果仍不明确就继续查；超过 45 秒仍不明确，**撤销订单**
4. 撤销没收到应答时，**用原商户订单号再次撤销**

> 这条规则与仓库里已有的 `MicropayPollPolicy`（3s 间隔 / 45s 超时 /
> 撤销前至少等 15s / 撤销后必须再查一次）是**一致的**。

### 完成前自检不可省略

按 `references/接入质量检查清单.md` 逐项核对；
APIv3 还要用 echo 接口实测签名验签与加解密；调用真实接口前须说明环境与影响并取得同意。

## 待确认（阻塞真实接入）

1. **API 版本：v2 还是 v3**？
   - 仓库现有的是 v2 形态（`MicropayClassifier` 解析 `return_code`/`result_code`/`err_code`，
     `trade_type=MICROPAY`），旧 Node 版也是 v2
   - v3 是现在新商户的默认选择（JSON + RSA 签名 + 平台证书/公钥）
2. **商户号、API 密钥 / 商户 API 证书**（真实扣款必需）
3. 是否已开通「付款码支付」产品权限
