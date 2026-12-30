"""Run a winning gamelet replay through the processed release and the real message listener."""
import functools
import http.server
import json
import pathlib
import secrets
import shutil
import sys
import threading

from playwright.sync_api import sync_playwright


class LocalFiles(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


def serve(folder):
    listener = http.server.ThreadingHTTPServer(('127.0.0.1', 0), functools.partial(LocalFiles, directory=folder))
    threading.Thread(target=listener.serve_forever, daemon=True).start()
    return 'http://127.0.0.1:' + str(listener.server_port)


def smoke(directory):
    folder = pathlib.Path(directory)
    slug = json.loads((folder/'ayrport-game.json').read_text())['gamelets'][0]['slug']
    # For a paid title, only the isolated folder can be served to the visitor.
    demo = folder/'gamelets'/slug
    kit = 'ember' if slug == 'ember-pass' else 'lantern'
    replay = json.loads((pathlib.Path(__file__).resolve().parents[3]/'sdk'/kit/'winning-replay.json').read_text())
    finish = next(tick for tick, level, *_ in replay['checks'] if level == 1)
    game = serve(demo if demo.is_dir() else folder)
    host = serve(folder)
    with sync_playwright() as tools:
        browser = tools.chromium.launch(executable_path=shutil.which('chromium'))
        page = browser.new_page(viewport={'width':390, 'height':844},has_touch=True)
        requests, faults = [], []
        page.on('request',lambda r: requests.append(r.url))
        page.on('pageerror',lambda e: faults.append(str(e)))
        page.goto(host + '/NOTICE.txt')
        page.set_content('<!doctype html><title>Gamelet host</title><body></body>')
        # Drive the actual RAF callback with exact input ticks even on a CPU-only CI machine.
        page.add_init_script("""(()=>{
          let n=0, t=0;
          const queue=new Map();
          window.requestAnimationFrame=callback=>{queue.set(++n,callback);return n};
          window.cancelAnimationFrame=key=>queue.delete(key);
          window.tick=(step=16.667)=>{t+=step;const work=Array.from(queue.values());queue.clear();for(const cb of work)cb(t)};
        })()""")
        nonce = secrets.token_hex(32)
        page.evaluate("""([origin,slug,nonce])=>{
          const type='ayrport.gamelet.v1', f=document.createElement('iframe');
          window.events=[];
          window.send=(event,payload={},token=nonce)=>f.contentWindow.postMessage({type,nonce:token,event,payload},origin);
          addEventListener('message', e=>{
            if(e.source===f.contentWindow&&e.origin===origin&&e.data.type===type&&e.data.nonce===nonce)
              events.push(e.data);
          });
          f.src=origin+'/index.html#'+new URLSearchParams({ayrport_gamelet:slug,ayrport_origin:location.origin,ayrport_nonce:nonce});
          document.body.append(f);
        }""",[game,slug,nonce])
        page.wait_for_timeout(300)
        frame = page.frames[1]
        frame.wait_for_load_state()
        page.evaluate("send('initialize',{},'fake')")
        page.wait_for_timeout(80)
        assert not page.evaluate('events')
        page.evaluate("send('initialize',{paused:true,muted:true,autoplay:true})")
        page.wait_for_function("events.some(m=>m.event==='audioState')",timeout=5000)
        assert page.evaluate("events.map(m=>m.event)") == ['ready','audioState']
        assert page.evaluate("events[1].payload.state") == 'muted'
        page.evaluate("send('mute',{muted:false});send('resume')")
        page.wait_for_function("events.some(m=>m.event==='started')")
        assert page.evaluate("events.filter(m=>m.event==='audioState').at(-1).payload.state") == 'blocked'
        # A real game input unlocks sound. Pause clears the input before the recorded run.
        frame.locator('canvas').press('ArrowRight')
        page.wait_for_function("events.some(m=>m.event==='audioState' && m.payload.state==='playing')",timeout=5000)
        page.evaluate("send('pause');send('resume');send('mute',{muted:true})")
        page.wait_for_function("events.at(-1).payload.state==='muted'",timeout=5000)
        frame.evaluate("""([inputs,finish])=>{
          tick(0);
          const changes=Object.fromEntries(inputs);
          let held=0;
          for(let i=1;i<=finish;){
            if(i in changes){
              const next=changes[i];
              for(const [mask,code] of [[1,'ArrowLeft'],[2,'ArrowRight'],[4,'Space']]){
                if((held^next)&mask) dispatchEvent(new KeyboardEvent(next&mask?'keydown':'keyup',{code}));
              }
              held=next;
            }
            let step=1;
            while(step<5 && i+step<=finish && !(i+step in changes)) step++;
            tick(step*16.667);
            i+=step;
          }
        }""", [replay['changes'], finish])
        page.wait_for_function("events.some(m=>m.event==='completed')",timeout=4000)
        messages=page.evaluate('events')
        assert [m['event'] for m in messages].count('started') == 1, messages
        assert [m['payload']['state'] for m in messages if m['event']=='audioState'] == [
            'muted', 'blocked', 'playing', 'blocked', 'muted'
        ], messages
        assert [m['payload']['outcome'] for m in messages if m['event']=='completed']==['won'],messages
        page.evaluate("send('dispose')")
        assert not [u for u in requests if 'ayrport.v2.js' in u or '/api/' in u],requests
        assert not faults, faults
        print(slug, 'processed gamelet verified in Chromium, forged nonce ignored, pause, mute, resume and one win without SDK access')
        browser.close()


if __name__ == '__main__':
    smoke(sys.argv[1])
