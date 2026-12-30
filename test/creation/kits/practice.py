"""Check a local API's real practice host and the exact processed ZIP. See README."""
import json
import pathlib
import shutil
import sys
import urllib.parse
import uuid

from playwright.sync_api import sync_playwright


def smoke(archive, app):
    url = urllib.parse.urlsplit(app)
    assert url.hostname in ('localhost', '127.0.0.1') or url.hostname.endswith('.localhost')
    project = json.loads(pathlib.Path(archive + '.json').read_bytes())
    with sync_playwright() as tools:
        browser = tools.chromium.launch(executable_path=shutil.which('chromium'))
        page = browser.new_page(viewport={'width': 390, 'height': 844}, has_touch=True)
        faults, writes, requests = [], [], []
        page.on('pageerror', lambda e: faults.append(str(e)))
        page.on('request', lambda req: (requests.append(req.url), writes.append(req.url) if req.method != 'GET' else None))
        page.goto(app + '/api/config')
        page.set_content('<!doctype html><title>Studio</title><body></body>')
        requests.clear()
        response = page.request.get(app + '/api/studio/kits/' + project['kit'])
        assert response.ok, response.status
        host = response.json()
        origin = host['origin']
        assert urllib.parse.urlsplit(origin).hostname.endswith('.localhost')
        address = origin + '/kit/' + host['kit'] + '/' + host['hash']
        for path in ('/api/config', '/health/ready', '/__launch', '/kit/unknown', '/robots.txt'):
            assert page.request.get(origin + path).status == 404, path
        assert page.request.get(address, headers={'Service-Worker': 'script'}).status >= 400
        assert page.request.get(address + '?replace=1').status == 404
        page.context.add_cookies([{'name': 'app-session', 'value': 'private', 'url': app}])
        nonce = str(uuid.uuid4())
        with page.expect_response(lambda r: r.url.split('#')[0] == address) as document:
            page.evaluate("""([url,origin,nonce])=>{
                window.events=[];
                const frame=document.createElement('iframe');
                frame.sandbox='allow-scripts allow-same-origin';
                frame.credentialless=true;
                frame.referrerPolicy='no-referrer';
                window.addEventListener('message',e=>{
                  if(e.origin===origin && e.source===frame.contentWindow && e.data.nonce===nonce)
                     events.push(e.data.event);
                });
                window.send=(event,payload,token=nonce)=>frame.contentWindow.postMessage(
                  {event,payload,type:'ayrport.practice.v1',nonce:token},origin);
                frame.src=url+'#'+nonce;
                document.body.append(frame);
            }""", [address, origin, nonce])
        assert not document.value.request.header_value('cookie')
        policy = document.value.headers['content-security-policy']
        assert "connect-src 'none'" in policy and 'frame-ancestors ' + app in policy
        page.wait_for_function("events.includes('ready')")
        payload = {'project': project, 'challenge': False}
        page.evaluate("payload=>send('start',payload,'fake')", payload)
        page.wait_for_timeout(100)
        assert page.evaluate('events') == ['ready']
        page.evaluate("payload=>send('start',payload)", payload)
        page.wait_for_function("events.includes('playing')")
        for _ in range(20):
            page.evaluate("""()=>{send('pause',true);send('mute',true);send('restart');send('pause',false)}""")
            page.wait_for_timeout(40)
        # Keep the burst. Bound each wait for progress, independent of the GPU's total redraw time.
        for count in range(1, 21):
            page.wait_for_function("n => events.filter(e=>e==='restarted').length >= n",
                                   arg=count, timeout=5000)
        page.evaluate("send('dispose');send('restart')")
        page.wait_for_timeout(100)
        assert page.evaluate('events') == ['ready', 'playing'] + ['restarted'] * 20, page.evaluate('events')
        assert not writes and not faults, (writes, faults)
        assert not [r for r in requests if '/api/' in r or '/__launch' in r], requests
        print('Practice host, no cookie, forged nonce rejected, 20 restarts, no API writes, disposal passed')
        browser.close()


if __name__ == '__main__':
    smoke(sys.argv[1], sys.argv[2] if len(sys.argv)>2 else 'http://localhost:18061')
