const {compare}=require('./compare_serial_note.cjs');
const SCHEMA='gmc-s01-serial-provider-handoff-v1';
const EDIT='primary:row-2500:note';
const PHASES=['source','write','readback'];
const VALUES=['S-01 R66 standalone probe','S-01 R66 sample 2','S-01 R66 sample 3',''];
const assert=require('node:assert/strict');
function fixture(mode){
 const nonce=(mode==='legacy'?'1':'2').repeat(32);
 const evidence=VALUES.map((_,Sequence)=>({Sequence,Complete:true,Source:{Commands:1,Commits:1,Errors:0,Unfinished:0},
  Write:{Commands:1,Commits:1,Errors:0,Unfinished:0},Readback:{Commands:1,Commits:0,Errors:0,Unfinished:0}}));
 let time=0;
 const raw=evidence.flatMap((_,i)=>PHASES.flatMap((p,j)=>Array.from({length:j===2?1:2},(_,k)=>({
  Phase:'r66_note/'+mode+'/'+i+'/'+p,Kind:k===0?'command':'commit',Failed:false,
  StartedTimestamp:++time,FinishedTimestamp:++time,Ms:1}))));
 return {NoteTraceContract:SCHEMA,Status:'PASS',SourceSha:'a'.repeat(40),Nonce:nonce,
  Database:'GmcSmetaPilot_SqlConcur_'+nonce.slice(0,12),DatabaseCreated:true,DatabaseRetained:true,DatabaseDeleted:false,HostsTouched:false,
  RowsPerDocument:2500,Schema32Writer:mode==='scoped',SchemaReview:false,ProtocolProbe:false,
  NoteObservation:{Schema:'gmc-s01-serial-note-diagnostic-v1',Mode:mode,Clients:1,LogicalEdit:EDIT,
   Edits:VALUES.map((v,i)=>({Schema:'gmc-s01-single-note-observation-v1',Mode:mode,Clients:1,LogicalEdit:EDIT,ConfirmedCommit:true,
    Original:i?VALUES[i-1]:'',Expected:v,Actual:v,SourceMs:1,WriteAckMs:2,ReadbackMs:3,ElapsedMs:6}))},
  NoteProviderEvidence:evidence,ProviderSamples:raw,NoteUnfinishedProviderPhases:[]};
}
const result=compare(fixture('legacy'),fixture('scoped'));
assert.equal(result.legacy.length,4);assert.equal(result.verifiedPairedBenchmark,false);
const bad=[o=>o.NoteTraceContract=null,o=>o.SourceSha='b'.repeat(40),o=>o.Database='office',
 o=>o.NoteObservation.Clients=2,o=>o.NoteObservation.Edits[0].Actual='different',o=>o.NoteObservation.Edits[2].Original='peer',
 o=>o.NoteUnfinishedProviderPhases.push('r66_note/scoped/0/write'),o=>o.ProviderSamples[0].Failed=true,
 o=>o.ProviderSamples[2].StartedTimestamp=0,o=>o.NoteProviderEvidence[0].Write.Commits=2,
 o=>o.ProviderSamples.push({...o.ProviderSamples[0],Phase:'r66_note/scoped/8/source'}),o=>o.NoteObservation.Edits[0].ElapsedMs=99];
for(const corrupt of bad){const scoped=fixture('scoped');corrupt(scoped);assert.throws(()=>compare(fixture('legacy'),scoped));}
console.log((bad.length+1)+'/13 synthetic producer-handoff cases passed');
