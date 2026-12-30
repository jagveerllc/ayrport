import {type Artwork, type Layer, blank, layer, pose} from './art-project';

/** Original, editable compositions drawn exclusively with the editor's native shapes. */
export function tide(): Artwork {
  const dawn = layer('Daybreak',{kind:'ellipse'},905,144,408,408,'#fffadd','#ffa541');
  dawn.keys=[{...pose(dawn),at:500,y:86}];
  const ridge=(name:string,y:number,fill:string,heights:number[]) =>
    layer(name,{kind:'path',closed:true,line:1,points:[
      ...heights.map((y,i)=>({x:i/(heights.length-1),y})),{x:1,y:1},{x:0,y:1}
    ]},0,y,1600,900-y,fill);
  const layers: Layer[] = [
    layer('Twilight',{kind:'rectangle'},0,0,1600,900,'#5e3e91','#f99173'),
    dawn,
    ridge('Foothills',297,'#b74361',[.39,.25,.34,.25,.42,.49,.42,.23,.31,.1,0]),
    ridge('Headland',382,'#693062',[0,.14,.12,.22,.25,.49,.59,.7]),
    layer('Water',{kind:'rectangle'},0,580,1600,320,'#e96467','#673562'),
    ...[260,176,201,117,80].map((width,i)=>layer('Glint '+(i+1),{kind:'ellipse'},1110-width/2+(i%2?-28:0),599+i*30,width,10,'#ffc576')),
    ridge('Shore',558,'#331f49',[.13,.04,0,.13,.17,.31,.39,.67,.71,.89,.95]),
    layer('Title',{kind:'text',text:'Afterglow',font:'serif',bold:true},93,107,763,170,'#fff7df'),
  ];
  return {...blank(),name:'Afterglow',layers};
}

export function orbit(): Artwork {
  const planet=layer('Planet',{kind:'ellipse'},244,244,712,712,'#6cfbcb','#4663df');
  const moon=layer('Moon',{kind:'ellipse'},862,200,140,140,'#ffaf71','#f76464');
  moon.keys=[{...pose(moon),at:500,x:969,y:345}];
  return {...blank(1200,1200),name:'Transit',layers:[
    layer('Space',{kind:'rectangle'},0,0,1200,1200,'#121634','#1b2052'),
    ...[0,1,2,3].map(i=>({...layer('Orbit '+(i+1),{kind:'ellipse'},40+i*36,552+i*29,1120-i*72,22,'#9499ef','#222550'),rotation:-32})),
    planet,moon,
    ...[0,1,2].map(i=>({...layer('Band '+(i+1),{kind:'ellipse'},20+i*16,582+i*31,1160-i*32,38-i*6,'#fff0aa','#ff867b'),rotation:-32})),
  ]};
}
