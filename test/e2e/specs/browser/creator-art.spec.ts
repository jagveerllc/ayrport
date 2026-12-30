import { expect, test,type Page,type BrowserContext } from '@playwright/test';
import { config, signedIn, workBy } from '../../lib/browser-app.ts';

async function openTitle(page:Page,context:BrowserContext,kind:'track'|'image'){
  await signedIn(context);
  await page.setViewportSize({width:390,height:844});
  const workspace='/api/workspaces/team';
  const api=workspace+'/games/item';
  const assets=workspace+'/assets';
  const instance=config({kinds:[kind]});
  const game={
    id:'item',kind,workspaceId:'team',slug:'sunset',title:'Sunset',work:workBy('Arcade'),
    audience:'Private',isPublished:false,isHidden:false,hasValidatedRelease:false,activeReleaseId:null,
    metadataRevision:1,liveMetadataRevision:1,stateToken:'ok',tags:[],description:'',contentNotes:''
  };
  const responses:Record<string,unknown>={
    '/api/config':{...instance,settings:{...instance.settings,studioMediaEnabled:true}},
    '/api/workspaces':[{id:'team',name:'Arcade',slug:'arcade',role:'Owner',kind:'Team',canPublish:true}],
    [workspace+'/usage']:{games:1,publishedGames:0,retainedBytes:0,deliveredBytesThisMonth:0,limits:{}},
    [workspace+'/games']:{items:[game],total:1,nextCursor:null},[api]:game,
    [api+'/media']:{items:[]}, [api+'/retention']:{releases:[]},[assets]:[]
  };
  let reservation:object|undefined;
  let project:Buffer|undefined;
  let staged=0;
  await context.route('**/api/**',route=>{
    const req=route.request();
    const path=new URL(req.url()).pathname;
    if(path===assets && req.method()==='POST'){
      reservation={...req.postDataJSON(),id:'saved',assetId:'file',version:1,usedBy:[]};
      return route.fulfill({json:{id:'saved'}});
    }
    if(path===assets+'/saved'){
      if(req.method()==='PUT'){
        project=req.postDataBuffer()!;
        responses[assets]=[reservation];
        return route.fulfill({json:reservation});
      }
      return route.fulfill({body:project,contentType:'application/octet-stream'});
    }
    if(path===api+'/draft'){
      if(req.method()==='PUT')return route.fulfill({json:{revision:'second'}});
      return route.fulfill({status:204,headers:{'X-Ayrport-Release-Revision':'0'}});
    }
    if(path===api+'/audio' && req.method()==='POST'){
      expect(req.headers()['x-ayrport-asset-versions']).toBe('saved');
      expect(req.headers()['content-type']).toBe('audio/mpeg');
      expect(req.postDataBuffer()?.length).toBeGreaterThan(512);
      expect(req.postDataBuffer()?.toString('latin1')).not.toContain('Original work by Arcade');
      staged++;
      return route.fulfill({json:{id:'master',status:'Pending'}});
    }
    if(path===api+'/audio/master')return route.fulfill({json:{id:'master',status:'Ready'}});
    if(path===api+'/media' && req.method()==='POST'){
      expect(req.postDataBuffer()?.includes(Buffer.from([137,80,78,71,13,10,26,10]))).toBe(true);
      expect(req.postDataBuffer()?.toString('latin1')).toContain('assetVersionIds');
      expect(req.postDataBuffer()?.toString('latin1')).not.toContain('Original work by Arcade');
      staged++;
      return route.fulfill({json:{id:'render',status:'Pending',altText:''}});
    }
    if(path===api+'/media/render')return route.fulfill({json:{id:'render',status:'Ready',altText:'',renditions:{}}});
    expect(req.method()).toBe('GET');
    return route.fulfill({json:responses[path]??[]});
  });
  await page.goto('/w/arcade/games/item');
  return ()=>staged;
}

test('editable artwork stays private until the exact rendering is reviewed and placed', async ({page,context})=>{
  const staged=await openTitle(page,context,'image');
  const open=page.getByRole('button',{name:'Create artwork or use library'});
  await open.click();
  const dialog=page.getByRole('dialog',{name:'Artwork studio'});
  const caption=dialog.getByPlaceholder('Describe the finished image');
  await caption.fill('Pink sun above a dark ridge');
  await caption.blur();
  await dialog.getByRole('button',{name:'Library',exact:true}).click();
  await dialog.getByRole('button',{name:'Save editable project'}).click();
  await dialog.getByPlaceholder('Who made this and how may it be used?').fill('Original work by Arcade');
  await dialog.getByRole('button',{name:'Save to library'}).click();
  await expect(dialog.getByRole('button',{name:'Save new version'})).toBeVisible();
  await dialog.getByRole('button',{name:'Close',exact:true}).click();
  expect(staged()).toBe(0);
  await open.click();
  await dialog.getByRole('button',{name:'Library',exact:true}).click();
  await dialog.getByRole('button',{name:/graphics · v1/}).click();
  await dialog.getByRole('button',{name:/Open project · v1/}).click();
  await expect(caption).toHaveValue('Pink sun above a dark ridge');
  await dialog.getByRole('button',{name:'Review PNG'}).click();
  await expect(dialog.getByRole('img',{name:'Pink sun above a dark ridge'})).toBeVisible();
  expect(staged()).toBe(0);
  await dialog.getByRole('button',{name:'Use this image'}).click();
  await expect.poll(staged).toBe(1);
  await expect(dialog).toBeHidden();
  await expect(page.getByPlaceholder(/Describe it, and how it moves/)).toHaveValue('Pink sun above a dark ridge');
  await page.getByRole('button',{name:'Resume artwork'}).click();
  await expect(caption).toHaveValue('Pink sun above a dark ridge');
});

test('a private score reopens and a local MP3 goes through recording verification',async({page,context})=>{
  const staged=await openTitle(page,context,'track');
  const open=page.getByRole('button',{name:'Compose or record'});
  await open.click();
  const dialog=page.getByRole('dialog',{name:'Sound studio'});
  const note=dialog.getByRole('button',{name:/^C4, step 1(,|$)/});
  await note.click();
  await expect(note).toHaveAttribute('aria-pressed','true');
  await dialog.getByRole('button',{name:'Library',exact:true}).click();
  await dialog.getByRole('button',{name:'Save editable project'}).click();
  await dialog.getByPlaceholder('Who made this and how may it be used?').fill('Original work by Arcade');
  await dialog.getByRole('button',{name:'Save to library'}).click();
  await expect(dialog.getByRole('button',{name:'Save new version'})).toBeVisible();
  await dialog.getByRole('button',{name:'Close',exact:true}).click();
  expect(staged()).toBe(0);
  await open.click();
  await dialog.getByRole('button',{name:'Library',exact:true}).click();
  await dialog.getByRole('button',{name:/sound · v1/}).click();
  await dialog.getByRole('button',{name:/Open project · v1/}).click();
  await expect(note).toHaveAttribute('aria-pressed','true');
  await dialog.getByRole('button',{name:'Review MP3'}).click();
  await expect.poll(()=>dialog.locator('audio').evaluate((a:HTMLAudioElement)=>a.duration)).toBeGreaterThan(0);
  expect(staged()).toBe(0);
  const use=dialog.getByRole('button',{name:'Use this recording'});
  await expect(use).toBeDisabled();
  await dialog.getByRole('checkbox',{name:/permission to use/}).check();
  await use.click();
  await expect.poll(staged).toBe(1);
  await expect(page.getByRole('button',{name:'Listen to the recording'})).toBeVisible();
  await page.getByRole('button',{name:'Resume sound'}).click();
  await expect(note).toHaveAttribute('aria-pressed','true');
});
