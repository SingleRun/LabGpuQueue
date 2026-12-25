import {test} from 'node:test'
import assert from 'node:assert/strict'
import {editions,noteContent,releaseNotice,releaseTime,rollout} from '../src/releaseModel.ts'

const current='1.9.8'
const catalog=[{version:current,notes:'本机版本'},{version:'1.9.2',notes:'上一版'}]
const plan={managed:true,service:current,desktop:current,client:current,phase:'scheduled',
  target:'1.10.0',notes:'更新标题\n第一项 · 详情\n第二项 · 更多',due:'2026-12-25T16:05:00.000Z',noticeId:'one'}

test('plans display Beijing time, respect desktop-only scope and have separate lifecycle markers',()=>{
  assert.equal(releaseTime(plan.due),'12 月 26 日 00:05')
  assert.equal(releaseTime(plan.due,true),'12/26 00:05')
  assert.equal(releaseTime('not a date'),'')
  assert.match(rollout(plan).text,/暂停派发.*排队顺序不变/)
  assert.doesNotMatch(rollout({...plan,desktopOnly:true}).text,/暂停派发/)
  const markers=[plan,{...plan,noticeId:'two'},{...plan,phase:'waiting'},{...plan,phase:'checking'},
    {...plan,phase:'completed',desktop:plan.target,restart:true},{...plan,phase:'completed',desktop:plan.target,client:plan.target}]
  assert.equal(new Set(markers.map(u=>releaseNotice(u,true).id)).size,markers.length)
  const legacy={...plan,noticeId:undefined}
  assert.notEqual(releaseNotice(legacy,true).id,releaseNotice({...legacy,due:'2026-12-26T13:00:00Z'},true).id)
})

test('a withdrawn, failed or rolled back plan never becomes a release or a success notice',()=>{
  for(const phase of ['cancelled','failed','rolled_back','idle']){
    const u={...plan,phase}
    assert.equal(releaseNotice(u,true),null)
    assert.deepEqual(editions(current,catalog,u).map(r=>r.version),[current,'1.9.2'])
    const stale={...u,desktop:'1.9.9',restart:true}
    assert.equal(releaseNotice(stale,true).version,'1.9.9')
    assert.equal(editions(current,catalog,stale)[0].notes,undefined)
  }
  assert.equal(releaseNotice({...plan,managed:false},true),null)
  assert.equal(releaseNotice(undefined,true),null)
})

test('a plan is separate from previously published desktop notes even at the same version',()=>{
  const published={...plan,desktop:plan.target,history:[{version:plan.target,notes:'仅界面已发布'}]}
  const list=editions(current,catalog,published)
  assert.equal(list[0].key,'plan/1.10.0')
  assert.equal(list[0].notes,plan.notes)
  assert.equal(list[1].key,'1.10.0')
  assert.equal(list[1].notes,'仅界面已发布')
  const done=editions(current,catalog,{...published,phase:'completed'})
  assert.deepEqual(done.map(x=>x.version),['1.10.0','1.9.8','1.9.2'])
  assert.equal(done[0].notes,plan.notes)
  assert.deepEqual(editions(current,[],undefined).map(x=>x.version),[current])
})

test('release descriptions preserve long unformatted text, missing notes and markup as plain data',()=>{
  assert.deepEqual(noteContent(plan.notes).changes,[{heading:'第一项',text:'详情'},{heading:'第二项',text:'更多'}])
  const long='<img onerror="oops">'+ '长'.repeat(1770)
  assert.equal(noteContent(long).changes[0].text,long)
  assert.equal(noteContent('  \r\n').changes.length,0)
  assert.equal(noteContent('标题\r\n说明').changes[0].text,'说明')
})
