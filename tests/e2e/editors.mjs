// Optional synthetic editor matrix. Build dependencies in a throwaway folder.
// No external documents or network destinations are used by the editors.
import {createRequire} from 'node:module';
import {join} from 'node:path';
import {readFileSync} from 'node:fs';
import assert from 'node:assert/strict';

export async function editorAssets(folder){
  const root=join(folder,'node_modules');
  const require=createRequire(join(folder,'package.json'));
  for(const [name,version] of Object.entries({'@excalidraw/excalidraw':'0.18.1','jspreadsheet-ce':'5.0.4',react:'18.3.1','react-dom':'18.3.1',esbuild:'0.28.2'}))
    assert.equal(JSON.parse(readFileSync(join(root,name,'package.json'))).version,version);
  const result=await require('esbuild').build({
    bundle:true,write:false,minify:true,conditions:['production'],format:'esm',
    define:{'process.env.NODE_ENV':'"production"'},
    stdin:{resolveDir:folder,contents:`
      import React from 'react';
      import {createRoot} from 'react-dom/client';
      import {Excalidraw} from '@excalidraw/excalidraw';
      createRoot(document.getElementById('drawing')).render(React.createElement(Excalidraw,{
        excalidrawAPI:api=>window.editor=api,autoFocus:false
      }));
    `},
  });
  const assets=new Map([['/editor.js',['text/javascript',result.outputFiles[0].contents]]]);
  for(const [path,file] of Object.entries({
    '/editor.css':'@excalidraw/excalidraw/dist/prod/index.css',
    '/formula.js':'@jspreadsheet/formula/dist/index.js',
    '/sheet.css':'jspreadsheet-ce/dist/jspreadsheet.css',
    '/sheet.js':'jspreadsheet-ce/dist/index.js',
    '/ui.css':'jsuites/dist/jsuites.css','/ui.js':'jsuites/dist/jsuites.js',
  }))assets.set(path,[path.endsWith('.css')?'text/css':'text/javascript',readFileSync(join(root,file))]);
  return (req,res)=>{
    const path=req.url.split('?')[0];
    let pair=assets.get(path);
    if(path==='/drawing')pair=['text/html',`<!doctype html><title>Whiteboard</title>
      <link rel="stylesheet" href="/editor.css"><div id="drawing" style="height:680px;width:1120px"></div>
      <script type="module" src="/editor.js"></script>`];
    if(path==='/spreadsheet')pair=['text/html',`<!doctype html><title>Sheet entry</title>
      <link rel="stylesheet" href="/ui.css"><link rel="stylesheet" href="/sheet.css">
      <script src="/ui.js"></script><script src="/formula.js"></script><script src="/sheet.js"></script>
      <label>Units<input id="units"></label><label>Rate<input id="rate"></label>
      <button id="apply">Apply to row</button><div id="sheet"></div>
      <script>
      window.grid=jspreadsheet(document.querySelector('#sheet'),{worksheets:[{
        data:[[0,0,'=A1*B1']],columns:[{title:'Count',type:'numeric'},{title:'Price',type:'numeric'},{title:'Total',type:'numeric'}]
      }]})[0];
      window.writes=0;
      document.querySelector('#apply').onclick=()=>{
        writes++;
        grid.setValue('A1',Number(document.querySelector('#units').value));
        grid.setValue('B1',Number(document.querySelector('#rate').value));
      }
      </script>`];
    if(!pair){res.writeHead(404);res.end();return;}
    res.writeHead(200,{'Content-Type':pair[0]+'; charset=utf-8','Content-Security-Policy':"default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'unsafe-eval'; style-src 'self' 'unsafe-inline'; connect-src 'none'"});res.end(pair[1]);
  };
}
export async function editorTrial({open,tool,pick,trial,n}){
  const sheet=await open('spreadsheet?'+n);
  await sheet.tab.waitForFunction(()=>window.grid);
  await trial('jspreadsheet-form',async()=>{
    const uid=name=>pick(sheet.controls,name).uid;
    await tool('fill_form',{pageId:sheet.pageId,fields:[{uid:uid('Units'),value:String(n+1)},{uid:uid('Rate'),value:'12'}],submit:uid('Apply to row')});
    const row=await sheet.tab.evaluate(()=>[writes,Number(grid.getValue('A1')),Number(grid.getValue('B1')),document.querySelector('td[data-x="2"][data-y="0"]').textContent]);
    assert.deepEqual(row,[1,n+1,12,String((n+1)*12)]);
  });
  await tool('close_page',{pageId:sheet.pageId});
  const drawing=await open('drawing?'+n);
  await drawing.tab.waitForFunction(()=>window.editor&&document.querySelector('canvas'));
  await trial('excalidraw-tool',async()=>{
    const {pageId}=drawing;
    const {controls}=await tool('take_snapshot',{pageId,limit:300});
    const choices=controls.filter(c=>/rectangle/i.test(c.name));
    if(choices.length!==1)throw Error('Expected one Rectangle tool. Fixture controls: '+JSON.stringify(controls.map(c=>c.name).slice(0,35)));
    assert.equal(await drawing.tab.evaluate(()=>editor.getAppState().activeTool.type),'selection');
    await tool('click',{pageId,uid:choices[0].uid});
    assert.equal(await drawing.tab.evaluate(()=>editor.getAppState().activeTool.type),'rectangle');
  });
  await tool('close_page',{pageId:drawing.pageId});
}
