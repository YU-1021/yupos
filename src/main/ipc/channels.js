/**
 * 通道常量集中再导出，避免各 handler 文件直接引用多层相对路径。
 */

export { IPC, EVENTS, ERROR_CODES as ERRORS } from '@shared/ipc-contract.mjs'
