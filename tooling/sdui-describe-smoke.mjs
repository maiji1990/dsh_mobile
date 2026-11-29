#!/usr/bin/env node
/**
 * ADR-0038 B2 real-runtime smoke: boot an isolated DSH web profile and call the
 * Host-only `sduiDescribe/describe` RPC exactly as the Android client does
 * (`GET /connect` token exchange, then `POST /api/<endpoint>` with the
 * `client-request` envelope).
 *
 * This is intentionally not a mock: the profile must already contain the
 * `@dshmobile/sdui-describe` plugin (the app installer writes it) and the
 * inspected plugin package must be installed. It prints only a sanitized
 * summary; the launch token and session cookie never enter the report.
 *
 * Usage:
 *   node tooling/sdui-describe-smoke.mjs \
 *     --dsh "$(command -v dsh)" \
 *     --dsh-home /path/to/isolated/home \
 *     --package dsh-opencode-go
 *
 * Exit codes: 0 = contract returned; 1 = RPC/contract failure; 2 = usage/boot failure.
 */

import { spawn } from 'node:child_process'
import { once } from 'node:events'

function parseArgs(argv) {
  const args = { packageName: 'dsh-opencode-go', timeoutMs: 90_000 }
  for (let index = 0; index < argv.length; index += 1) {
    const flag = argv[index]
    const value = argv[index + 1]
    switch (flag) {
      case '--dsh': args.dsh = value; index += 1; break
      case '--dsh-home': args.dshHome = value; index += 1; break
      case '--package': args.packageName = value; index += 1; break
      case '--timeout-ms': args.timeoutMs = Number(value); index += 1; break
      default: throw new Error(`unknown argument: ${flag}`)
    }
  }
  if (!args.dsh || !args.dshHome || !args.packageName) {
    throw new Error('required: --dsh <executable> --dsh-home <dir> --package <npm-name>')
  }
  return args
}

function sanitize(text) {
  return text.replaceAll(/token=[A-Za-z0-9_-]+/g, 'token=<redacted>')
}

async function bootServer(args) {
  const child = spawn(args.dsh, ['web', '--no-open', '--port', '0', '--host', '127.0.0.1'], {
    env: { ...process.env, DSH_HOME: args.dshHome },
    stdio: ['ignore', 'pipe', 'pipe'],
  })
  let output = ''
  child.stdout.on('data', (chunk) => { output += chunk.toString() })
  child.stderr.on('data', (chunk) => { output += chunk.toString() })
  child.on('error', (error) => { output += `\nspawn error: ${error.message}` })

  const deadline = Date.now() + args.timeoutMs
  while (Date.now() < deadline) {
    const match = /http:\/\/127\.0\.0\.1:(\d+)\/\?token=([A-Za-z0-9_-]+)/.exec(output)
    if (match) return { child, port: Number(match[1]), token: match[2], output: () => sanitize(output) }
    if (child.exitCode !== null) break
    await new Promise(resolve => setTimeout(resolve, 250))
  }
  child.kill('SIGTERM')
  throw new Error(`DSH web did not publish a launch URL within ${args.timeoutMs} ms:\n${sanitize(output).split('\n').slice(-20).join('\n')}`)
}

async function callContract(baseUrl, token, packageName) {
  const connect = await fetch(`${baseUrl}/connect?token=${encodeURIComponent(token)}&interactions=answer`, {
    redirect: 'manual',
  })
  const cookies = connect.headers.getSetCookie?.() ?? []
  if (connect.status !== 302 || cookies.length === 0) {
    throw new Error(`token exchange failed: HTTP ${connect.status}, cookies=${cookies.length}`)
  }
  const cookie = cookies.map(value => value.split(';', 1)[0]).join('; ')
  const response = await fetch(`${baseUrl}/api/sduiDescribe/describe`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', cookie },
    body: JSON.stringify({
      type: 'client-request',
      rpcId: 'rpc-sdui-describe-smoke',
      method: 'sduiDescribe/describe',
      payload: { args: { packageName } },
    }),
  })
  if (!response.ok) throw new Error(`describe HTTP ${response.status}`)
  return await response.json()
}

const args = parseArgs(process.argv.slice(2))
const server = await bootServer(args)
try {
  const decoded = await callContract(`http://127.0.0.1:${server.port}`, server.token, args.packageName)
  const result = decoded?.result ?? {}
  if (decoded?.type !== 'server-response' || result.ok !== true) {
    const error = result.error ?? { code: 'missing-result', message: 'no result' }
    console.error(`SDUI_DESCRIBE_SMOKE_FAIL ${JSON.stringify({ code: error.code, message: error.message })}`)
    process.exitCode = 1
  } else {
    const value = result.value ?? {}
    const endpoints = Array.isArray(value.endpoints) ? value.endpoints : []
    const opaque = endpoints.flatMap(endpoint => (endpoint.parameters ?? []).filter(p => p.opaque === true)).length
    const withResultSchema = endpoints.filter(endpoint => endpoint.result !== undefined).length
    console.log(`SDUI_DESCRIBE_SMOKE_OK ${JSON.stringify({
      schemaVersion: value.schemaVersion,
      package: value.package,
      endpoints: endpoints.length,
      services: value.services ?? [],
      opaqueParameters: opaque,
      endpointsWithResultSchema: withResultSchema,
      diagnostics: value.diagnostics ?? [],
    })}`)
    if (value.package !== args.packageName || value.schemaVersion !== 1) {
      console.error('SDUI_DESCRIBE_SMOKE_FAIL contract identity mismatch')
      process.exitCode = 1
    }
  }
} finally {
  server.child.kill('SIGTERM')
  await Promise.race([once(server.child, 'exit'), new Promise(resolve => setTimeout(resolve, 3_000))])
}
