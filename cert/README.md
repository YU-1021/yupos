# 商户 API 证书目录

把微信支付商户平台下载的证书放在此目录（仅**撤销订单 / 申请退款**这类资金回滚接口需要）：

- `apiclient_cert.pem`
- `apiclient_key.pem`

注意事项：

1. 该目录已被 `.gitignore` 排除，**严禁提交到任何代码库**；
2. 付款码支付（micropay）与查询订单（orderquery）**不需要**证书；
3. 缺少证书时，超时撤销会按 `pay.allowReverseFallback` 配置降级为"提示人工核对账单"。
