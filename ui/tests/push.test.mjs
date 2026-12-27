import {test} from 'node:test'
import assert from 'node:assert/strict'
import {prepareSpec,templates,templateTab,uuid,groupIndexes,retryable} from '../src/pushModel.ts'

const target='11111111-1111-4111-8111-111111111111'
const base={target,wake:true,success:templates.success,failure:templates.failure,alert:templates.alert}
test('placeholder is never saved and Tab respects focus, input method and existing text',()=>{
  assert.ok(prepareSpec({target,wake:true},['success'],1).error)
  assert.equal(templateTab('Tab',false,false,''),true)
  for(const args of [['Tab',true,false,''],['Tab',false,true,''],['Tab',false,false,' '],['Enter',false,false,'']]){
    assert.equal(templateTab(...args),false)
  }
})
test('only explicitly selected events are saved and first alert requires a group',()=>{
  assert.deepEqual(prepareSpec(base,['failure','alert'],1).value,{target,wake:true,title:undefined,failure:base.failure})
  assert.equal(prepareSpec(base,['success','alert'],2).value.alert,base.alert)
  assert.ok(prepareSpec(base,['alert'],2).error)
  assert.ok(prepareSpec({...base,success:' '.repeat(30)},['success'],1).error)
  assert.ok(prepareSpec({...base,success:'x'.repeat(2001)},['success'],1).error)
})
test('target and selection are bounded and batch selection survives item removal',()=>{
  assert.ok(uuid(target))
  for(const x of ['current','00000000-0000-0000-0000-000000000000','test',target+'0'])assert.ok(!uuid(x))
  for(const count of [0,51])assert.ok(prepareSpec(base,['success'],count).error)
  assert.deepEqual(groupIndexes([{key:1},{key:3},{key:4}],['3','4']),[2,3])
  assert.deepEqual(groupIndexes([{key:3},{key:4}],['3','4']),[1,2])
})
test('only failed or ambiguous deliveries offer a manual retry',()=>{
  for(const state of ['failed','uncertain','wake_failed'])assert.ok(retryable({state}))
  for(const state of ['queued','sending','waking','processing','delivered','cancelled'])assert.ok(!retryable({state}))
})
