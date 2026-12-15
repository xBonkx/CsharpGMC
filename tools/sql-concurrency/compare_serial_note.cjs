#!/usr/bin/env node
'use strict';
const fs=require('node:fs');
const SCHEMA='gmc-s01-serial-provider-handoff-v1';
const EDIT='primary:row-2500:note';
const PHASES=['source','write','readback'];
const VALUES=['S-01 R66 standalone probe','S-01 R66 sample 2','S-01 R66 sample 3',''];
function requireThat(ok,m){if(!ok)throw Error(m);}
function validate(report,mode) {
  const validTime=n=>Number.isFinite(n)&&n>=0;
  requireThat(report?.NoteTraceContract===SCHEMA && report.Status==='PASS','expected complete versioned opt-in report');
  requireThat(/^[a-f0-9]{40}$/.test(report.SourceSha) && /^[a-f0-9]{32}$/.test(report.Nonce) &&
    report.Database==='GmcSmetaPilot_SqlConcur_'+report.Nonce.slice(0,12) &&
    report.DatabaseCreated===true && report.DatabaseRetained===true &&
    report.DatabaseDeleted===false && report.HostsTouched===false &&
    report.RowsPerDocument===2500 && report.Schema32Writer===(mode==='scoped') &&
    report.SchemaReview===false && report.ProtocolProbe===false,'report is not a matching owned Pilot mode');
  const series=report.NoteObservation;
  requireThat(series?.Schema==='gmc-s01-serial-note-diagnostic-v1' && series.Mode===mode &&
    series.Clients===1 && series.LogicalEdit===EDIT && series.Edits?.length===VALUES.length &&
    report.NoteProviderEvidence?.length===VALUES.length && Array.isArray(report.ProviderSamples) &&
    Array.isArray(report.NoteUnfinishedProviderPhases),'invalid serial observation');
  requireThat(report.NoteUnfinishedProviderPhases.length===0,'unfinished diagnostic provider events');
  const raw=report.ProviderSamples.filter(s=>s.Phase?.startsWith('r66_note/'));
  const keys=new Set();
  const steps=VALUES.map((expected,i)=>{
    const edit=series.Edits[i], op=report.NoteProviderEvidence[i];
    requireThat(edit?.Schema==='gmc-s01-single-note-observation-v1' && edit.Mode===mode &&
      edit.Clients===1 && edit.LogicalEdit===EDIT && edit.ConfirmedCommit===true &&
      edit.Original===(i?VALUES[i-1]:'') && edit.Expected===expected && edit.Actual===expected,
      'exact predecessor/committed/readback value mismatch at step '+i);
    const times=[edit.SourceMs,edit.WriteAckMs,edit.ReadbackMs,edit.ElapsedMs];
    requireThat(times.every(validTime) && Math.abs(times[0]+times[1]+times[2]-times[3])<0.01,
      'invalid phase durations');
    requireThat(op?.Sequence===i && op.Complete===true,'missing complete operation evidence');
    const phases={}; let previousEnd=0;
    for(const phase of PHASES) {
      const key='r66_note/'+mode+'/'+i+'/'+phase; keys.add(key);
      const events=raw.filter(s=>s.Phase===key);
      requireThat(events.length>0 && events.every(s=>['commit','command'].includes(s.Kind) && s.Failed===false &&
        Number.isSafeInteger(s.StartedTimestamp) && Number.isSafeInteger(s.FinishedTimestamp) &&
        s.StartedTimestamp>=previousEnd && s.FinishedTimestamp>=s.StartedTimestamp && validTime(s.Ms)),
        'missing/failed/unordered raw phase '+phase);
      previousEnd=events.reduce((max,e)=>Math.max(max,e.FinishedTimestamp),previousEnd);
      const counts={Commands:events.filter(e=>e.Kind==='command').length,Commits:events.filter(e=>e.Kind==='commit').length};
      const recorded=op[phase[0].toUpperCase()+phase.slice(1)];
      requireThat(counts.Commands>0 && recorded?.Commands===counts.Commands &&
        recorded.Commits===counts.Commits && recorded.Errors===0 && recorded.Unfinished===0 &&
        (phase!=='write'||counts.Commits===1),'summary disagrees with raw provider phase '+phase);
      phases[phase]=counts;
    }
    return {step:i,original:edit.Original,expected,actual:edit.Actual,phases,unadjustedMs:{
      source:times[0],writeAck:times[1],readback:times[2],elapsed:times[3]}};
  });
  requireThat(raw.every(s=>keys.has(s.Phase)),'unexpected diagnostic phase or client');
  return steps;
}
function compare(legacy,scoped){
  const first=validate(legacy,'legacy'), second=validate(scoped,'scoped');
  requireThat(legacy.SourceSha===scoped.SourceSha && legacy.Nonce!==scoped.Nonce,
    'requires two distinct fixtures from the same source SHA');
  return {schema:'gmc-s01-serial-note-diagnostic-comparison-v1',sourceSha:legacy.SourceSha,
    clientsPerArm:1,verifiedPairedBenchmark:false,legacy:first,scoped:second};
}
function load(path){
  const max=16*1024*1024;
  if(fs.statSync(path).size>max)throw Error('report exceeds 16 MiB');
  return JSON.parse(fs.readFileSync(path,'utf8').replace(/^\uFEFF/,''));
}
if(require.main===module){
  try{
    if(process.argv.length!==4)throw Error('Usage: node compare_serial_note.cjs legacy-baseline.json scoped-baseline.json');
    console.log(JSON.stringify(compare(load(process.argv[2]),load(process.argv[3])),null,2));
  }catch(e){console.error('R66: '+e.message);process.exitCode=2;}
}
module.exports={compare};
