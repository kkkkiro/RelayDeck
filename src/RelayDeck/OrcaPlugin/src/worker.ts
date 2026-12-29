import type { OrcaWorkerApi } from 'orca/worker'
import { randomUUID } from 'node:crypto'
import { access, readFile, rename, rm, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import type { Account, Limit, Session, View } from './protocol'
import { ROOT } from './root'

type Saved = { id: string; name: string; home: string; limits: Limit[]; checked: string | null; login?: string | null; hidden?: boolean }
const ID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i

const json = async (file: string) => JSON.parse(await readFile(join(ROOT, file), 'utf8'))

// The same rules as OrcaStore.Pick in RelayDeck: a window that has reset is full again, and the account whose
// fullest-used common window has the most room comes first.
const room = (limit: Limit, now: number) => (limit.resets && Date.parse(limit.resets) <= now ? 100 : limit.left)

async function accounts(): Promise<{ list: Account[]; auto: string | null }> {
  const now = Date.now()
  const saved: Saved[] = (await json('accounts.json')).accounts.filter((a: Saved) => !a.hidden)
  const rows = await Promise.all(saved.map(async (a) => {
    const limits = a.limits.map((l) => ({ ...l, left: room(l, now) }))
    const common = limits.filter((l) => l.common)
    const ends = common.map((l) => (l.resets ? Date.parse(l.resets) : 0)).filter((t) => t > now)
    return {
      ready: await access(join(a.login ?? a.home, '.credentials.json')).then(() => true, () => false),
      end: ends.length ? Math.min(...ends) : Infinity,
      row: { id: a.id, name: a.name, limits, checked: a.checked, left: common.length ? Math.min(...common.map((l) => l.left)) : null }
    }
  }))
  const best = rows.filter((r) => r.ready).sort((a, b) =>
    (b.row.left ?? 0.5) - (a.row.left ?? 0.5) || (a.end === b.end ? 0 : a.end - b.end))[0]
  return { list: rows.map((r) => r.row), auto: best?.row.id ?? null }
}

type Choice = { next: string; autoSwitch: boolean }
async function choice(): Promise<Choice> {
  try {
    const { next, autoSwitch } = await json('choice.json')
    return { next: typeof next === 'string' && next ? next : 'auto', autoSwitch: autoSwitch !== false }
  } catch {
    return { next: 'auto', autoSwitch: true }
  }
}
async function save(change: Partial<Choice>): Promise<void> {
  const file = join(ROOT, 'choice.json')
  const temp = file + '.' + randomUUID() + '.tmp'
  try {
    await writeFile(temp, JSON.stringify({ ...(await choice()), ...change }))
    await rename(temp, file)
  } finally {
    await rm(temp, { force: true })
  }
}

let timer: NodeJS.Timeout | undefined

export default function activate(orca: OrcaWorkerApi): void {
  async function sessions(): Promise<Session[]> {
    if (!orca.host.has('agents.list')) return []
    const names = new Map<string, string>((await json('accounts.json')).accounts.map((a: Saved) => [a.id, a.name]))
    const { agents } = await orca.host.call('agents.list')
    const rows = agents.filter((a) => a.agent === 'claude' && a.sessionId && ID.test(a.sessionId))
    return Promise.all(rows.map(async (a) => ({
      id: a.sessionId!,
      title: a.title || 'Claude',
      account: await readFile(join(ROOT, 'sessions', a.sessionId!.toLowerCase() + '.txt'), 'utf8').then((t) => names.get(t.trim()) ?? null, () => null)
    })))
  }

  async function view(): Promise<View> {
    try {
      const [{ list, auto }, { next, autoSwitch }, open] = await Promise.all([accounts(), choice(), sessions().catch(() => [])])
      const known = next === 'auto' || list.some((a) => a.id === next) ? next : 'auto'
      return { next: known, auto, accounts: list, sessions: open, autoSwitch, error: null }
    } catch {
      return { next: 'auto', auto: null, accounts: [], sessions: [], autoSwitch: true, error: 'RelayDeck에서 Orca를 다시 연결하세요.' }
    }
  }

  let shown = ''
  async function status(v: View): Promise<void> {
    const id = v.next === 'auto' ? v.auto : v.next
    const a = v.accounts.find((x) => x.id === id)
    const text = (a ? (v.next === 'auto' ? '자동 · ' : '') + a.name + (a.left === null ? '' : ' ' + Math.floor(a.left) + '%') : 'Claude 계정').slice(0, 64)
    if (text === shown || !orca.host.has('statusBar.update')) return
    await orca.host.call('statusBar.update', { id: 'account', text })
    shown = text
  }

  async function show(): Promise<View> {
    const v = await view()
    await status(v).catch((e) => orca.log(String(e)))
    return v
  }

  orca.panels.handle('accounts.get', show)
  orca.panels.handle('accounts.choose', async ({ next }) => {
    const { list } = await accounts()
    if (next !== 'auto' && !list.some((a) => a.id === next)) throw Object.assign(new Error('unknown account'), { code: 'invalid_params' })
    await save({ next })
    return show()
  })
  orca.panels.handle('accounts.autoSwitch', async ({ on }) => {
    await save({ autoSwitch: on === true })
    return show()
  })
  void show()
  timer = setInterval(() => void show(), 30_000)
  timer.unref()
}

export function deactivate(): void {
  clearInterval(timer)
}
