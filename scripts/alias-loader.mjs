/**
 * Node ESM 解析钩子：把构建期别名 @shared/* 映射到项目 shared 目录。
 * 这样冒烟测试可以直接引用 src 下的真实模块，无需先打包。
 */

import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const sharedDir = path.join(root, 'shared')

export function resolve(specifier, context, nextResolve) {
  if (specifier === '@shared' || specifier.startsWith('@shared/')) {
    const rel = specifier.replace(/^@shared\/?/, '')
    const target = path.join(sharedDir, rel)
    return { url: pathToFileURL(target).href, shortCircuit: true }
  }
  return nextResolve(specifier, context)
}
