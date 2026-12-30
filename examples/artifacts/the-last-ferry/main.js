// The Last Ferry. A self-contained sketch for a proposed single-file Studio starter.
// The host only needs to load this script at the end of a page with a viewport meta tag.
(() => {
'use strict';
document.title = "The Last Ferry";
const style = document.createElement("style");
style.textContent = `
*{box-sizing:border-box}body{margin:0;background:#091c31;color:#fff3da;font:16px/1.5 system-ui,sans-serif}
main{position:relative;min-height:max(600px,100svh);overflow:hidden;isolation:isolate}
#sea{position:absolute;z-index:-2;width:100%;height:100%;inset:0}
main:before{content:"";position:absolute;inset:0;z-index:-1;background:linear-gradient(100deg,#07172acf 0,#09182e8a 27%,transparent 57%)}
button{cursor:pointer;color:inherit;background:none;font:inherit;font-size:14px;font-weight:550;border:1px solid #ffe8bd59;border-radius:32px;padding:12px 22px;transition:background .2s}
button:hover{background:#efecff22}button:focus-visible{outline:3px solid #ffc782;outline-offset:4px}
button.primary{color:#112334;background:#ffda99;border:none;display:inline-flex;align-items:center;gap:22px;padding:14px 24px}
button.primary:hover{background:#ffecc7}.primary span{font:22px/1 Georgia,serif}
header,footer{display:flex;align-items:center;justify-content:space-between;position:absolute;left:5%;right:5%}
header{top:5%}footer{bottom:4.5%}header strong,.eyebrow,footer small{font:600 11px/1.45 system-ui,sans-serif;letter-spacing:.22em;text-transform:uppercase}
header strong{display:flex;align-items:center;gap:13px}header svg{width:27px;height:27px}
header button,footer button{font-size:13px;background:#071c3391;padding:8px 16px}
#page{position:absolute;left:8%;top:46%;transform:translateY(-50%);width:39%;max-width:580px}
.eyebrow{color:#ffc78b;display:flex;gap:13px;align-items:center}.eyebrow:before{content:"";height:1px;background:currentColor;width:32px}
h1{font:normal clamp(50px,6.8vw,110px)/.98 Georgia,"Times New Roman",serif;letter-spacing:-.048em;margin:24px 0}
h1:focus{outline:none}
p{font-size:clamp(16px,1.37vw,21px);font-weight:400;color:#fff6e9;line-height:1.58;max-width:380px;margin:0 0 30px;text-shadow:0 1px 6px #0c2439}
[hidden]{display:none!important}footer small{letter-spacing:.15em;color:#eadbc7}
#lamps{display:flex;gap:10px;margin-bottom:16px}#lamps button{display:grid;gap:5px;justify-items:center;background:#10273ce0;border-radius:14px;min-width:84px;padding:13px}
#lamps button:before{display:block;content:"";height:8px;width:8px;border-radius:6px;background:#ffe7b4}
#lamps button[aria-pressed=true]:before{width:40px;background:#ffa361}
#note{display:block;font-size:14px;margin-bottom:18px;max-width:380px}
#page[data-step="2"] h1{font-size:clamp(40px,4.7vw,76px)}
#page[data-step="2"] p{margin-bottom:18px}
#boat{transition:transform 5s ease-in-out}#boat g{animation:float 3s ease-in-out infinite alternate}
#home{transition:opacity 1.2s;opacity:0}#home.lit{opacity:1}
#beam{transform-origin:1040px 311px;animation:sweep 10s ease-in-out infinite alternate}
#waves{animation:tide 6s ease-in-out infinite alternate}
@keyframes sweep{from{transform:rotate(-3deg)}to{transform:rotate(7deg)}}
@keyframes tide{to{transform:translateX(14px)}}
@keyframes float{to{transform:translateY(5px)}}
main.print:before{background:none}main.print #page,main.print header strong,main.print footer small{visibility:hidden}
@media(max-aspect-ratio:5/4){#sea{width:135%;left:-35%}#page{left:6%;width:45%} main:before{background:linear-gradient(95deg,#07182ce0,#09223d99 33%,transparent 64%)}}
@media(max-width:720px),(max-aspect-ratio:4/5){
main{min-height:max(740px,100svh);background:#091b2a}
#sea{height:60%;width:100%;left:0}
main:before{background:linear-gradient(180deg,transparent 34%,#091b2a96 47%,#091b2a 60%)}
#page{transform:none;top:auto;left:7%;width:86%;bottom:13%;display:flex;flex-direction:column;align-items:flex-start}
h1{font-size:clamp(45px,9vw,72px);margin:15px 0}p{margin-bottom:20px;line-height:1.45}
#page[data-step="2"]{background:#0a1c2cec;padding:20px;border-radius:20px;bottom:12%}
#page[data-step="2"] h1{font-size:33px}#lamps button{padding:10px;min-width:67px}
header{top:3%}footer{bottom:3%}footer small{font-size:9px}
main.print #sea{height:min(100%,174vw);top:50%;transform:translateY(-50%)}}
@media(prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}}
`;
document.head.append(style);

// A seeded landscape makes a stable illustration with no downloaded resources.
let seed=4711;
const rand = () => (seed = seed * 16807 % 2147483647) / 2147483647;
const marks = (count, fn) => Array.from({length:count},fn).join("");
const stars=marks(135,()=>`<circle cx="${rand()*1440}" cy="${rand()*422}" r="${rand()*1.35+.4}" opacity="${rand()*.65+.23}"/>`);
const water=marks(210,()=>{
  const z=rand(), x=rand()*1440;
  return `<rect x="${x}" y="${563+z*325}" width="${rand()*65+3}" height="${.7+z*1.6}" opacity="${rand()*.24+.04}"/>`;
});
const shine=marks(93,()=>{
  const z=rand(),w=5+rand()*57;
  return `<rect x="${746+(rand()-.5)*(75+270*z)-w/2}" y="${562+z*156}" width="${w}" height="${rand()*3+.8}" opacity="${(1-z)*.7+.15}"/>`;
});
const trees=(start,end,y,h,slope)=>marks(Math.floor((end-start)/16),(_,i)=>{
  const size=(.35+.65*rand())*h, x=start+i*16;
  return `<use href="#fir" transform="translate(${x} ${y+slope*(x-start)}) scale(${size/100})"/>`;
});
document.body.innerHTML=`
<main>
<svg id="sea" xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1440 900" preserveAspectRatio="xMidYMid slice" role="img" aria-label="At sunset a red and ivory lighthouse overlooks a ferry in a fjord.">
<defs>
  <linearGradient id="sky" x2="0" y2="1"><stop stop-color="#0a1d37"/><stop offset=".38" stop-color="#27577a"/><stop offset=".64" stop-color="#ab7a84"/><stop offset=".88" stop-color="#ffad78"/><stop offset="1" stop-color="#ffe0a4"/></linearGradient>
  <linearGradient id="bay" x2="0" y2="1"><stop stop-color="#fb996b"/><stop offset=".13" stop-color="#907889"/><stop offset=".4" stop-color="#336782"/><stop offset="1" stop-color="#0c233c"/></linearGradient>
  <linearGradient id="light"><stop stop-color="#fff1b7" stop-opacity="0"/><stop offset="1" stop-color="#ffe29a" stop-opacity=".7"/></linearGradient>
  <radialGradient id="flare"><stop stop-color="#ffd177" stop-opacity=".96"/><stop offset="1" stop-color="#ffad52" stop-opacity="0"/></radialGradient>
  <path id="fir" d="M-2 0L-3 -14L-24 -9L-11 -33L-21 -30L-9 -51L-16 -47L-5 -70L-10 -67L0 -100L10 -67L6 -70L15 -46L9 -50L20 -28L13 -30L24 -8L4 -14L3 0Z"/>
</defs>
<path fill="url(#sky)" d="M0 0H1440V568H0z"/>
<g fill="#fff0c5">${stars}</g>
<circle cx="745" cy="449" r="249" fill="url(#flare)" opacity=".51"/>
<circle cx="745" cy="449" r="85" fill="#ffe0a2"/>
<g fill="none" stroke="#ffc995" opacity=".28"><circle cx="745" cy="449" r="98"/><circle cx="745" cy="449" r="124"/></g>
<path fill="#ffbc91" opacity=".45" d="M454 397L649 386L712 398L420 400ZM748 445L882 436L995 444ZM984 192L1234 180L1394 189ZM579 355L653 350L688 355Z"/>
<path fill="#976573" d="M0 480L310 428L448 473L506 449L625 502L701 493L749 509L801 493L844 503L890 467L919 478L1097 377L1440 427V577H0Z"/>
<path fill="#514c68" d="M0 381L140 390L223 431L365 393L425 449L514 462L558 492L673 525L712 539L796 542L876 504L944 489L999 462L1142 400L1440 346V578H0Z"/>
<path fill="#2a415a" d="M0 428L160 410L360 495L457 495L592 531L651 550L746 562L827 538L909 481L1000 487L1181 418L1353 302L1440 295V570H0Z"/>
<path fill="url(#bay)" d="M0 559H1440V900H0Z"/>
<g id="waves"><g fill="#b6e4e6">${water}</g><g fill="#ffe19e">${shine}</g></g>
<g fill="#122b40"><path d="M0 470L303 490L573 562L620 577H0Z"/>${trees(0,510,490,95,.14)}</g>
<g stroke="#223247" stroke-width="3" fill="none" stroke-linecap="round">
<path d="M809 296q10 -1 15 7q4 -10 18 -13M855 265q7 0 11 6q6 -8 13 -8M857 321q7 -2 12 4q5 -8 12 -8"/>
</g>

<!-- Ferry and its wake -->
<g id="boat" transform="translate(769 619)">
  <g><path d="M-109 11H-22M-72 16h86" stroke="#ffe4ae" stroke-width="2"/>
  <path d="M-44 -4H44L29 10H-33Z" fill="#0d2539"/><path d="M-34 -5V-18H25V-5" fill="#ffc085"/>
  <path d="M-35 -18H27M-20 -19V-28H1V-19M-11 -30V-43" fill="#102740" stroke="#102740" stroke-width="3"/>
  <path stroke="#243445" stroke-width="6" stroke-dasharray="7 3" d="M-29 -12H21"/>
  <circle cx="-11" cy="-42" r="3" fill="#ffce77"/></g>
</g>
<!-- Tall cedars and rocky outcrop -->
<g fill="#163246">${trees(1153,1450,467,190,-.42)}</g>
<path fill="#122238" d="M870 665L909 605L928 587L939 532L986 509L1010 482L1153 457L1231 405L1343 389L1440 322V900H1135L1088 758L992 750Z"/>
<path fill="#965659" d="M881 660L913 603L929 581L940 532L1003 488L1033 483L994 528L973 531L983 543L940 558L932 603Z"/>
<path fill="#3d4056" d="M932 600L944 562L1034 519L985 524L1011 493L1120 473L1046 546L1004 554L991 605L975 586L944 624L901 654Z"/>
<path fill="#241f35" d="M864 672L888 634L946 615L994 568L976 623L1121 510L1124 742Z"/>
<path fill="#525068" d="M833 671L860 648L902 640L871 664L908 663L963 623L929 668Z"/>
<path fill="#17273c" d="M834 672L898 652L1010 633L1102 679L1034 701Z"/>
<path fill="#0b2033" d="M1006 494L1038 474L1120 446L1226 426L1440 227V900H1032L1138 703L1072 607L1195 493L1143 477Z"/>
<!-- Lighthouse and keeper's house -->
<path fill="#f9d49a" d="M1070 472V439L1113 404L1165 428V455Z"/>
<path fill="#a6493c" d="M1050 442L1099 402L1153 395L1189 427L1129 433L1103 411L1071 440Z"/>
<path fill="#3e3346" d="M1128 433L1189 427V453L1128 467Z"/>
<path fill="#183247" d="M1091 468V439H1107V463Z"/><path fill="#ffcd7a" d="M1143 441h10v11h-10ZM1164 438h10v11h-10Z"/>
<path fill="#ffdaa0" d="M995 492L1017 330H1063L1083 471Z"/>
<path fill="#db5640" d="M1012 372H1068L1073 407H1007ZM1001 450L1079 439L1084 475L995 492Z"/>
<path fill="#5c3042" opacity=".57" d="M1047 330L1062 328L1085 478L1058 483Z"/>
<path fill="#182f42" d="M1020 485V460A8 8 0 0 1 1036 460V481ZM1028 359v-13h8v13Zm-5 73v-14h9v14Z"/>
<path fill="#1b2739" d="M1002 324H1078L1065 337H1014ZM1016 324V298H1064V324ZM1007 298L1040 276L1073 298Z"/>
<path fill="#e96748" d="M1007 298L1040 276L1034 296Z"/>
<path d="M1040 280V256M1003 325V311H1016M1061 311h15v15" fill="none" stroke="#172338" stroke-width="3"/>
<path fill="#ffea94" d="M1020 303h10v19h-10ZM1034 303h12v19h-12ZM1050 303h10v19h-10Z"/>
<g id="beam"><path fill="url(#light)" d="M1040 305L438 196V407L1040 318Z"/></g>
<circle cx="1040" cy="311" r="76" fill="url(#flare)" opacity=".77"/>
<g id="home"><circle cx="1040" cy="311" r="148" fill="url(#flare)"/><circle cx="1040" cy="311" r="11" fill="#fff8c7"/></g>
<g fill="#091b2a">${trees(1208,1463,569,334,-.42)}${trees(1283,1490,692,395,-.41)}
<path d="M1440 440L1166 561L1090 703L970 744L823 799L691 845L472 871L0 666V900H1440Z"/>
<path d="M0 589L110 631L197 723L316 763L492 852L613 900H0Z"/>${trees(0,429,748,193,.29)}</g>
<g fill="#18334a"><path d="M950 890L1102 756L1257 743L1160 764ZM213 874L51 740L155 765Z"/></g>
</svg>
<header><strong><svg viewBox="0 0 32 32" aria-hidden="true"><path stroke="#ffd594" stroke-width="1.5" fill="none" d="M1 21Q6 17 11 21T21 21T31 21M1 27Q6 23 11 27T21 27T31 27M5 17a11 11 0 1 1 22 0M10 17a6 6 0 1 1 12 0"/></svg> Gull Island</strong>
<button id="sound" aria-pressed="false">Sound off</button></header>
<section id="page"></section>
<footer><small>48° 32′ N &nbsp; / &nbsp; 123° 01′ W</small><button id="art" aria-pressed="false">View illustration</button></footer>
</main>`;
const $ = s => document.querySelector(s);
const scene = $('#sea'), story = $('#page');
function frame(){
  const narrow = matchMedia('(max-width:720px),(max-aspect-ratio:4/5)').matches;
  scene.setAttribute('preserveAspectRatio', 'xMidYMid slice');
  scene.setAttribute('viewBox', narrow ? '571 52 660 790' : '0 0 1440 900');
}
window.addEventListener('resize', frame);
frame();
const chapters = [
  ['Dusk  ·  20:17','The last ferry','On her first night alone in the tower, Kit sees a familiar boat waiting outside the reef.','Read the log'],
  ['Keeper’s log  ·  20:20','A note in ink','“Two long flashes with a short one between them. That’s how your father will know it’s safe to cross.”','Take the watch'],
  ['Signal room  ·  20:22','Light the way','Tap a lamp to switch its flash between short and long. Send the signal from the log.','Send signal'],
  ['Harbour  ·  20:28','Safe home','The ferry glides past the reef. From the wheelhouse, a pocket torch answers. Long, short, long.','Start again']
];
function show(step){
  const [label,title,copy,next] = chapters[step];
  story.dataset.step = step;
  story.innerHTML = `<div class="eyebrow">${label}</div><h1 tabindex="-1">${title}</h1><p>${copy}</p>` +
    (step===2 ? '<div id="lamps" role="group" aria-label="Three lantern flashes"></div><output id="note" aria-live="polite"></output>' : '') +
    `<button id="next" class="primary">${next} <span aria-hidden="true">→</span></button>`;
  const btn = $('#next');
  if(step===2){
    const pattern = [false,false,false];
    pattern.forEach((_,i)=>{
      const lamp = document.createElement("button");
      function paint(){
        lamp.textContent = pattern[i]?'Long':'Short';
        lamp.setAttribute("aria-label", "Flash "+(i+1)+", "+lamp.textContent);
        lamp.setAttribute("aria-pressed",pattern[i]);
      }
      lamp.onclick = () => {pattern[i]=!pattern[i];paint();$('#note').textContent='';};
      paint();
      $('#lamps').append(lamp);
    });
    btn.onclick = ()=>{
      if(pattern[0] && !pattern[1] && pattern[2]) show(3);
      else $('#note').textContent='The ferry waits. The log says long, short, long.';
    };
  } else btn.onclick = ()=> show((step+1)%chapters.length);
  $('#home').classList.toggle('lit',step===3);
  $('#boat').style.transform = step===3?'translate(918px, 711px)':'translate(769px, 619px)';
  if (step>0) $('h1').focus({preventScroll:true});
}
show(0);
$('#art').onclick = e=>{
  const hidden=$('main').classList.toggle("print");
  e.currentTarget.setAttribute("aria-pressed",hidden);
  e.currentTarget.textContent=hidden?'Back to story':'View illustration';
};
// Generate a soft, slowly fluctuating wash of surf on demand. No audio downloads.
let ctx, active=false;
function beach(){
  ctx=new AudioContext();
  const noise=ctx.createBuffer(1,ctx.sampleRate*5,ctx.sampleRate);
  const xs=noise.getChannelData(0);
  for(let i=0;i<xs.length;i++) xs[i]=Math.random()*2-1;
  const ocean=ctx.createBufferSource(), filter=ctx.createBiquadFilter(), gain=ctx.createGain();
  ocean.buffer=noise; ocean.loop=true;
  filter.type='lowpass'; filter.frequency.value=820;
  gain.gain.value=.067;
  const tide=ctx.createOscillator(), rate=ctx.createGain();
  tide.frequency.value=.125;rate.gain.value=.038;
  tide.connect(rate).connect(gain.gain);tide.start();
  ocean.connect(filter).connect(gain).connect(ctx.destination);ocean.start();
}
if(!window.AudioContext) $('#sound').hidden=true;
function toggleSound(on){
  if(!ctx)beach();
  active=on;
  if(active)ctx.resume();else ctx.suspend();
  $('#sound').setAttribute('aria-pressed',active);
  $('#sound').textContent=active?'Sound on':'Sound off';
}
$('#sound').onclick=()=>toggleSound(!active);
document.addEventListener('visibilitychange',()=>{if(document.hidden && active)toggleSound(false);});
})();
