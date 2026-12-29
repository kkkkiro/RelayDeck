import { atom, Heading, List, ListItem, plugin, read, set, Stack, Switch, Text } from 'orca'
import type { PanelContext } from 'orca'
import type { Account, View } from './protocol'

const view = atom<View | null>(null)
const failed = atom(false)

async function load(): Promise<void> {
  try {
    set(view, await plugin.request('accounts.get'))
    set(failed, false)
  } catch {
    set(failed, true)
  }
}
async function choose(next: string): Promise<void> {
  try {
    set(view, await plugin.request('accounts.choose', { next }))
    set(failed, false)
  } catch {
    set(failed, true)
  }
}
async function autoSwitch(on: boolean): Promise<void> {
  try {
    set(view, await plugin.request('accounts.autoSwitch', { on }))
    set(failed, false)
  } catch {
    set(failed, true)
  }
}
export function setup(ctx: PanelContext): void {
  void load()
  const timer = setInterval(() => void load(), 5000)
  ctx.subscriptions.push({ dispose: () => clearInterval(timer) })
}

const limits = (a: Account) =>
  a.limits.length ? a.limits.map((l) => l.name + ' ' + Math.floor(l.left) + '%').join(' · ') + ' 남음' : '한도 정보 없음'

export default function Panel() {
  const v = read(view)
  if (!v) return <Text muted>{read(failed) ? '계정을 불러오지 못했습니다.' : '계정을 불러오는 중…'}</Text>
  if (v.error) return <Text tone="danger">{v.error}</Text>
  const name = (id: string | null) => v.accounts.find((a) => a.id === id)?.name
  return (
    <Stack gap="md">
      <Heading level={2}>새 세션 계정</Heading>
      <List label="새 세션 계정">
        <ListItem key="auto" title="자동" icon={v.next === 'auto' ? 'check' : 'zap'} current={v.next === 'auto'}
          description={'한도가 가장 많이 남은 계정' + (name(v.auto) ? ' · 지금은 ' + name(v.auto) : '')} onPress={() => choose('auto')} />
        {v.accounts.map((a) => (
          <ListItem key={a.id} title={a.name} icon={v.next === a.id ? 'check' : 'agent'} current={v.next === a.id}
            description={limits(a)} onPress={() => choose(a.id)} />
        ))}
      </List>
      {read(failed) ? <Text tone="danger" size="xs">바꾸지 못했습니다. 다시 눌러 주세요.</Text> : null}
      <Text muted size="xs">한 번 고르면 바꿀 때까지 새 세션에 계속 적용됩니다. 이미 연 세션은 처음 계정을 유지합니다.</Text>
      <Switch label="한도가 떨어지면 다른 계정으로 이어가기" checked={v.autoSwitch} onChange={(on) => autoSwitch(on)} />
      <Text muted size="xs">세션이 한도로 멈추면 남은 한도가 있는 계정으로 옮겨 멈춘 작업을 이어갑니다. 터미널에서는 Claude Code가 묻는 계정 변경 확인을 직접 선택하세요.</Text>
      {v.sessions.length ? (
        <Stack gap="xs">
          <Heading level={3}>이 작업공간의 세션</Heading>
          <List label="이 작업공간의 세션">
            {v.sessions.map((s) => (
              <ListItem key={s.id} title={s.title} description={s.account ?? 'Orca 기본 계정'} />
            ))}
          </List>
        </Stack>
      ) : null}
    </Stack>
  )
}
