/**
 * 操作员口令哈希：scrypt + 随机盐 + 定时安全比较。
 * 参考工程把口令明文入库，本项目不沿用该做法。
 */

import crypto from 'node:crypto'

const KEYLEN = 32
const SCRYPT_OPTS = { N: 16384, r: 8, p: 1, maxmem: 64 * 1024 * 1024 }

/** @returns {string} 'scrypt$<saltHex>$<hashHex>' */
export function hashPassword(plain) {
  const salt = crypto.randomBytes(16)
  const hash = crypto.scryptSync(String(plain ?? ''), salt, KEYLEN, SCRYPT_OPTS)
  return `scrypt$${salt.toString('hex')}$${hash.toString('hex')}`
}

export function verifyPassword(plain, stored) {
  try {
    const [scheme, saltHex, hashHex] = String(stored || '').split('$')
    if (scheme !== 'scrypt' || !saltHex || !hashHex) return false
    const expected = Buffer.from(hashHex, 'hex')
    const actual = crypto.scryptSync(String(plain ?? ''), Buffer.from(saltHex, 'hex'), expected.length, SCRYPT_OPTS)
    return crypto.timingSafeEqual(expected, actual)
  } catch {
    return false
  }
}

export function hasPassword(stored) {
  return typeof stored === 'string' && stored.startsWith('scrypt$')
}
