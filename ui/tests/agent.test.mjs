import {test} from 'node:test'
import assert from 'node:assert/strict'
import {registration,serverName,promptExamples,toolGuide,verifyPrompt} from '../src/agent.ts'

const path="D:\\实验 & GPU\\Alice's $Lab\\gpuq.exe"

test('PowerShell keeps user names, spaces and shell characters within a literal path',()=>{
  assert.equal(registration(path,'service','cli'),
    "codex mcp add lab_gpu_queue -- 'D:\\实验 & GPU\\Alice''s $Lab\\gpuq.exe' mcp")
  assert.ok(registration("D:\\Li’s Lab\\gpuq.exe",'readonly','cli').includes("Li’’s Lab"))
})

test('JSON and TOML round-trip the actual Windows path and arguments for each environment',()=>{
  for(const mode of ['service','readonly','demo']){
    const name=serverName(mode),args=mode==='demo'?['--demo','mcp']:['mcp']
    assert.deepEqual(JSON.parse(registration(path,mode,'json')),{mcpServers:{[name]:{command:path,args}}})
    const lines=registration(path,mode,'toml').split('\n')
    assert.equal(lines[0],'[mcp_servers.'+name+']')
    assert.equal(JSON.parse(lines[1].slice('command = '.length)),path)
    assert.deepEqual(JSON.parse(lines[2].slice('args = '.length)),args)
    assert.ok(verifyPrompt(mode).includes(name+' 调用 gpu_status'))
    assert.ok(promptExamples(mode).every(({text})=>text.includes(name+'。')))
  }
})

test('editing a running command requires separate stop consent, a fresh revision and an explicit restart',()=>{
  const {text}=promptExamples('service').find(({label})=>label==='修改运行中命令')
  assert.match(text,/gpu_status.*pause-task.*confirm_stop.*子进程.*未保存.*同意停止.*confirmStop=true/)
  assert.match(text,/超时.*冻结.*释放名额.*gpu_get.*canEditCommand=true.*gpu_command.*revision.*gpu_edit_command.*等我决定/)
  assert.match(new Map(toolGuide('service')).get('gpu_edit_command'),/canEditCommand=true.*暂停/)
  assert.ok(!promptExamples('readonly').some(({text})=>text.includes('gpu_edit_command')))
})

test('demo registration cannot replace the shared queue and has no real process claims',()=>{
  assert.notEqual(serverName('demo'),serverName('service'))
  assert.ok(registration(path,'demo','cli').endsWith("' --demo mcp"))
  assert.ok(!registration(path,'service','cli').includes('--demo'))
  assert.ok(!toolGuide('demo').some(([name])=>name==='gpu_claim'))
})

test('read-only help offers monitoring only, while shared help covers the current public tools',()=>{
  assert.deepEqual(toolGuide('readonly').map(([name])=>name),['gpu_status','gpu_monitor'])
  assert.ok(promptExamples('readonly').every(({text})=>!text.includes('gpu_submit')))
  assert.deepEqual(toolGuide('service').map(([name])=>name),[
    'gpu_status','gpu_submit_batch','gpu_queue','gpu_monitor','gpu_get','gpu_submit','gpu_command','gpu_edit_command','gpu_wait','gpu_logs','gpu_usage','gpu_claim','gpu_manage','gpu_cancel'])
  assert.ok(promptExamples('service').some(({text})=>text.includes('gpu_submit')&&text.includes('gpu_wait')&&text.includes('原编号')))
})
