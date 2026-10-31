/**
 * 生成 scrypt 交叉验证向量（P5 的验收输入）。
 *
 * 为什么需要它：.NET 没有内置 scrypt，本项目自己实现了 RFC 7914。
 * 自己写密码学代码不能靠"看着对"——用旧版（Node）的 crypto.scryptSync
 * 生成一批 `scrypt$salt$hash` 向量，C# 侧逐条复现，
 * 才算证明"新旧两版能校验同一批口令"。
 *
 * 用法：node scripts/make-password-vectors.mjs
 * 产出：dotnet/tests/fixtures/password-vectors.json
 */

import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'

const OUT = path.resolve('dotnet/tests/fixtures/password-vectors.json')

// 与旧版 src/main/util/password.js 完全一致的参数
const KEYLEN = 32
const OPTS = { N: 16384, r: 8, p: 1, maxmem: 64 * 1024 * 1024 }

/** 固定盐，保证基准可复现 */
function derivedHex(password, saltHex, keylen = KEYLEN) {
  return crypto
    .scryptSync(password, Buffer.from(saltHex, 'hex'), keylen, OPTS)
    .toString('hex')
}

const cases = []

// 覆盖：纯 ASCII、中文、空口令、长口令、含特殊字符
const samples = [
  { plain: '', salt: '00000000000000000000000000000000' },
  { plain: 'a', salt: '0102030405060708090a0b0c0d0e0f10' },
  { plain: '1234', salt: 'ffffffffffffffffffffffffffffffff' },
  { plain: 'cashier', salt: '00112233445566778899aabbccddeeff' },
  { plain: '老板口令', salt: 'deadbeefdeadbeefdeadbeefdeadbeef' },
  { plain: 'with space & symbol!@#$%^&*()', salt: '0f1e2d3c4b5a69788796a5b4c3d2e1f0' },
  { plain: 'a'.repeat(200), salt: '11223344556677889900aabbccddeeff' }
]

for (const sample of samples) {
  const hash = derivedHex(sample.plain, sample.salt)
  cases.push({
    plain: sample.plain,
    saltHex: sample.salt,
    hashHex: hash,
    // 旧版存储格式：直接拿去给 C# 侧校验
    stored: `scrypt$${sample.salt}$${hash}`
  })
}

// 另外给一条"哈希长度不同"的用例，验证"以存储长度为准派生"的行为
{
  const salt = 'abcdefabcdefabcdefabcdefabcdefab'
  const hash = derivedHex('short', salt, 16)
  cases.push({
    plain: 'short',
    saltHex: salt,
    hashHex: hash,
    stored: `scrypt$${salt}$${hash}`,
    note: 'dkLen=16，验证以存储长度为准派生'
  })
}

fs.writeFileSync(
  OUT,
  `${JSON.stringify({ generatedBy: 'scripts/make-password-vectors.mjs', params: { N: OPTS.N, r: OPTS.r, p: OPTS.p, keylen: KEYLEN }, cases }, null, 2)}\n`,
  'utf8'
)

console.log('口令向量已生成')
console.log('  文件 :', OUT)
console.log('  用例 :', cases.length)
for (const c of cases) {
  console.log(`    ${JSON.stringify(c.plain).padEnd(32)} -> ${c.hashHex.slice(0, 24)}…`)
}
