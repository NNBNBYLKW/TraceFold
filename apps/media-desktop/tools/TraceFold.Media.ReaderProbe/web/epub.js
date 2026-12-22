import { EpubNavigator, EpubPreferences, HttpFetcher, Link, Locator, Manifest, Publication } from "/vendor/readium.js";

const visiblePixelMinimum=0.5;
const readingColorSchemes=Object.freeze({
  white:{backgroundColor:"#FFFFFF",textColor:"#121212"},
  paper:{backgroundColor:"#F4ECD8",textColor:"#2B241B"},
  dark:{backgroundColor:"#171A1B",textColor:"#F2F4F5"},
});
function readiumPreferences(value) {
  return {
    fontSize:value.fontSize,
    scroll:value.scroll,
    backgroundColor:value.backgroundColor,
    textColor:value.textColor,
  };
}
function normalizeFragment(value) {
  return String(value??"").replace(/^#/,"");
}
function numericRect(value) {
  if(!value)return null;
  const x=Number(value.left??value.x);
  const y=Number(value.top??value.y);
  const width=Number(value.width);
  const height=Number(value.height);
  if(![x,y,width,height].every(Number.isFinite))return null;
  return {x,y,left:x,top:y,right:x+width,bottom:y+height,width,height};
}
function positiveRect(value) {
  return value&&value.width>visiblePixelMinimum&&value.height>visiblePixelMinimum;
}
function intersectRects(...values) {
  const rects=values.map(numericRect);
  if(rects.some(value=>!value))return null;
  const left=Math.max(...rects.map(value=>value.left));
  const top=Math.max(...rects.map(value=>value.top));
  const right=Math.min(...rects.map(value=>value.right));
  const bottom=Math.min(...rects.map(value=>value.bottom));
  if(right-left<=visiblePixelMinimum||bottom-top<=visiblePixelMinimum)return null;
  return {x:left,y:top,left,top,right,bottom,width:right-left,height:bottom-top};
}
function rectEvidence(value) {
  const rect=numericRect(value);
  return rect?{x:rect.x,y:rect.y,width:rect.width,height:rect.height}:null;
}
function renderedVisibility(element,boundary=null) {
  let current=element;
  let depth=0;
  while(current&&depth++<64){
    if(current.hidden===true||current.getAttribute?.("aria-hidden")==="true")
      return {visible:false,reason:"hidden-attribute"};
    const inline=current.style;
    if(inline?.display==="none")return {visible:false,reason:"display-none"};
    if(inline?.visibility==="hidden"||inline?.visibility==="collapse")
      return {visible:false,reason:"visibility-hidden"};
    if(inline?.opacity!==""&&Number.isFinite(Number(inline?.opacity))
      &&Number(inline.opacity)<=0)return {visible:false,reason:"opacity-zero"};
    const view=current.ownerDocument?.defaultView;
    if(typeof view?.getComputedStyle==="function"){
      let computed;
      try{computed=view.getComputedStyle(current);}
      catch{return {visible:false,unknown:true,reason:"style-unavailable"};}
      if(computed?.display==="none")return {visible:false,reason:"display-none"};
      if(computed?.visibility==="hidden"||computed?.visibility==="collapse")
        return {visible:false,reason:"visibility-hidden"};
      if(computed?.opacity!==""&&Number.isFinite(Number(computed?.opacity))
        &&Number(computed.opacity)<=0)return {visible:false,reason:"opacity-zero"};
    }
    if(current===boundary)break;
    current=current.parentElement;
  }
  return {visible:true};
}

export class EpubReader {
  constructor(surface,fixture,emit,status) {
    Object.assign(this,{surface,fixture,emit,status});
    this.preferences={fontSize:1,scroll:false,colorScheme:"white",...readingColorSchemes.white};
    this.toc=[];
    this.targetObservationTimeoutMs=5000;
    this.navigationSequence=0;
    this.viewportObservationSequence=0;
    this.pendingTargetObservation=null;
  }
  async open(saved) {
    const base=new URL(".",this.fixture.url).href;
    // The fetcher performs real requests into the bounded native ZIP resource table.
    this.fetcher=new HttpFetcher(undefined,base);
    const raw=await this.fetcher.get(new Link({href:"manifest.json"})).readAsJSON();
    const manifest=Manifest.deserialize(raw); if(!manifest)throw Error("Readium rejected manifest");
    manifest.setSelfLink(this.fixture.url);
    this.pub=new Publication({manifest,fetcher:this.fetcher});
    this.positions=await this.pub.positionsFromManifest();
    if(!this.positions.length) throw Error("Readium positions list is empty");
    this.spine=new Set(raw.readingOrder.map(l=>l.href));
    this.toc=Array.isArray(raw.toc)?raw.toc:[];
    const listeners={
      frameLoaded:()=>this.status(`EPUB frame loaded — selection/vertical appearance await operator; positions=${this.positions.length}`),
      positionChanged:locator=>this.emit("locator",{locator:{format:"epub",readium:locator.serialize()},positionsAlgorithm:"synthetic-paragraph-anchor-v1"}),
      viewportChanged:viewport=>this.observeTargetViewport(viewport),timelineItemChanged:()=>{},tap:()=>false,click:()=>false,zoom:()=>{},miscPointer:()=>{},scroll:()=>{},customEvent:()=>{},
      handleLocator:()=>false,
      textSelected:selection=>{const selected=selection.locator;
        const effective=selected??this.navigator.currentLocator;
        const readium=effective.serialize();
        const locations=readium.locations??{};
        const hasFragment=Array.isArray(locations.fragments)&&locations.fragments.length>0;
        const hasPosition=Number.isInteger(locations.position);
        const hasProgression=typeof locations.progression==="number"&&Number.isFinite(locations.progression);
        const capability=!hasFragment&&!hasPosition&&!hasProgression?"href-only":
          `href+${hasFragment?"fragment":""}${hasFragment&&(hasPosition||hasProgression)?"+":""}${hasPosition?"position":""}${hasPosition&&hasProgression?"+":""}${hasProgression?"progression":""}`;
        this.emit("selection",{text:selection.text.slice(0,2000),
          locator:{format:"epub",readium},
          locatorSource:selected?"selection.locator":"currentLocator.fallback",
          locatorCapability:capability,
          frameRect:{x:selection.x,y:selection.y,width:selection.width,height:selection.height},coordinates:"Readium BasicTextSelection frame coordinates"});},
      contentProtection:()=>{},contextMenu:()=>{},peripheral:()=>{}
    };
    const initial=saved?this.validate(saved):undefined;
    this.navigator=new EpubNavigator(this.surface,this.pub,listeners,this.positions,initial,
      {preferences:readiumPreferences(this.preferences),defaults:{},injectables:{rules:[],allowedDomains:[]},upgradeInsecureRequests:"never"});
    const loaded=await this.navigator.load(); if(loaded===false)throw Error("Readium load returned false");
    return {engine:"Readium EpubNavigator",navigator:"2.14.0",shared:"2.8.0",positions:this.positions.length,
      layout:this.navigator.layout,verticalExpected:this.fixture.id==="epub-vertical",
      isolation:"Upstream blob iframe uses allow-same-origin allow-scripts; this probe accepts owned script-free fixtures only",
      toc:this.toc,preferences:{...this.preferences}};
  }
  validate(saved) {
    if(saved.format!=="epub"||!saved.readium||!this.spine.has(saved.readium.href))throw Error("Locator outside fixture spine");
    const p=saved.readium.locations?.progression;
    if(p!==undefined&&(!Number.isFinite(p)||p<0||p>1))throw Error("Invalid EPUB progression");
    const locator=Locator.deserialize(saved.readium);if(!locator)throw Error("Invalid Readium locator");return locator;
  }
  targetFromLocator(saved) {
    const readium=saved?.readium??saved,locations=readium?.locations??{};
    return {href:typeof readium?.href==="string"?readium.href:null,
      fragments:Array.isArray(locations.fragments)
        ?locations.fragments.map(value=>String(value).replace(/^#/,""))
        :[],
      position:Number.isInteger(locations.position)?locations.position:null,
      progression:typeof locations.progression==="number"&&Number.isFinite(locations.progression)
        ?locations.progression:null};
  }
  beginTargetObservation(saved,operation) {
    const target=this.targetFromLocator(saved);
    if(!target.href)throw Error("EPUB target has no href");
    this.cancelTargetObservation("superseded");
    const token=++this.navigationSequence;
    let resolve;
    const promise=new Promise(value=>{resolve=value;});
    const timer=setTimeout(()=>this.completeTargetObservation(token,{
      status:"Unobservable",
      reason:operation==="toc"
        ?"No exact active-frame target evidence became available before the bounded wait."
        :"No confirming post-navigation viewport report arrived before the bounded wait.",
      lastObservation:this.pendingTargetObservation?.lastObservation??null
    }),this.targetObservationTimeoutMs);
    this.pendingTargetObservation={token,target,operation,promise,resolve,timer,lastObservation:null,
      requestAccepted:null,viewportSequenceAtStart:this.viewportObservationSequence,
      observationDeadlineMs:Date.now()+this.targetObservationTimeoutMs,
      exactFrameAnimationRequest:null};
    return {token,promise};
  }
  completeTargetObservation(token,result) {
    const pending=this.pendingTargetObservation;
    if(!pending||pending.token!==token)return false;
    clearTimeout(pending.timer);
    this.cancelExactFrameInspection(pending);
    this.pendingTargetObservation=null;
    pending.resolve({...result,target:pending.target,operation:pending.operation,
      requestAccepted:pending.requestAccepted,observedAtUtc:new Date().toISOString()});
    return true;
  }
  cancelTargetObservation(reason) {
    const pending=this.pendingTargetObservation;
    if(!pending)return;
    clearTimeout(pending.timer);
    this.cancelExactFrameInspection(pending);
    this.pendingTargetObservation=null;
    pending.resolve({status:"Cancelled",reason,target:pending.target,operation:pending.operation,
      requestAccepted:pending.requestAccepted,lastObservation:pending.lastObservation,
      observedAtUtc:new Date().toISOString()});
  }
  evaluateTargetViewport(target,viewport) {
    const href=target.href;
    const readingOrder=Array.isArray(viewport?.readingOrder)?viewport.readingOrder:[];
    const progressions=viewport?.progressions;
    const range=typeof progressions?.get==="function"?progressions.get(href):progressions?.[href];
    if(!readingOrder.includes(href)||!range)
      return {status:"NotVisible",reason:"The requested EPUB chapter is not in the reported viewport.",
        evidence:{href,readingOrder}};
    const visible=Array.isArray(range.visibleFragmentIds)
      ?range.visibleFragmentIds.map(value=>String(value).replace(/^#/,"")):[];
    const active=typeof range.fragmentId==="string"?range.fragmentId.replace(/^#/,""):null;
    const fragmentMatch=target.fragments.length
      ?target.fragments.some(fragment=>fragment===active||visible.includes(fragment))
      :null;
    const positionMatch=target.position!==null&&Array.isArray(viewport?.positions)
      ?viewport.positions.includes(target.position):null;
    const progressionMatch=target.progression!==null
      &&Number.isFinite(range.start)&&Number.isFinite(range.end)
      ?target.progression>=Math.min(range.start,range.end)-1e-6
        &&target.progression<=Math.max(range.start,range.end)+1e-6
      :null;
    const evidence={href,activeFragment:active,visibleFragments:visible,
      targetFragments:target.fragments,targetPosition:target.position,
      targetProgression:target.progression,range:{start:range.start,end:range.end},
      viewportPositions:viewport?.positions??null,fragmentMatch,positionMatch,progressionMatch};
    if(fragmentMatch===true)
      return {status:"ConfirmedVisible",source:"visible-fragment",evidence};
    if(positionMatch===true)
      return {status:"ConfirmedVisible",source:"registered-position-in-viewport",evidence};
    if(progressionMatch===true)
      return {status:"ConfirmedVisible",source:"registered-progression-in-viewport",evidence};
    return {status:"NotVisible",reason:"The chapter is visible, but the requested anchor was not confirmed in its reported range.",
      evidence};
  }
  evaluateTargetFrame(target) {
    const requestedFragments=(target.fragments??[]).map(normalizeFragment).filter(Boolean);
    const baseEvidence={requestedHref:target.href,requestedFragments,
      targetPosition:target.position,targetProgression:target.progression};
    const failure=(status,code,reason,extra={})=>({status,code,reason,
      evidence:{...baseEvidence,...extra}});
    const pool=this.navigator?.pool;
    if(!pool||typeof pool._frameFor!=="function")
      return failure("Unobservable","exact-frame-unavailable",
        "The exact EPUB frame API is unavailable.");
    const frame=pool._frameFor(target.href);
    if(!frame)
      return failure("Unobservable","exact-frame-unavailable",
        "The exact EPUB frame is not loaded.");
    const currentFrames=Array.isArray(pool.currentFrames)?pool.currentFrames:[];
    const exactFrameCurrent=currentFrames.includes(frame);
    if(!exactFrameCurrent)
      return failure("NotVisible","exact-frame-not-current",
        "The exact EPUB frame is loaded but is not the active frame.",
        {exactFrameCurrent:false});
    let iframe;
    try{iframe=frame.iframe;}
    catch{
      return failure("Unobservable","exact-frame-unavailable",
        "The active EPUB frame is no longer available.",{exactFrameCurrent:true});
    }
    if(!iframe)
      return failure("Unobservable","exact-frame-unavailable",
        "The active EPUB frame has no iframe element.",{exactFrameCurrent:true});
    const attached=!!this.surface&&typeof this.surface.contains==="function"
      &&this.surface.contains(iframe)&&iframe.isConnected!==false;
    if(!attached)
      return failure("NotVisible","exact-frame-not-attached",
        "The exact EPUB frame is not attached to the reading surface.",
        {exactFrameCurrent:true});
    const surfaceVisibility=renderedVisibility(this.surface);
    if(surfaceVisibility.unknown)
      return failure("Unobservable","exact-frame-style-unavailable",
        "The exact EPUB frame visibility is unavailable.",
        {exactFrameCurrent:true,attached:true});
    if(!surfaceVisibility.visible)
      return failure("NotVisible","exact-frame-not-visible",
        "The exact EPUB frame is not visible in the reading viewport.",
        {exactFrameCurrent:true,attached:true,hiddenBy:surfaceVisibility.reason});
    const frameVisibility=renderedVisibility(iframe,this.surface);
    if(frameVisibility.unknown)
      return failure("Unobservable","exact-frame-style-unavailable",
        "The exact EPUB frame visibility is unavailable.",
        {exactFrameCurrent:true,attached:true});
    if(!frameVisibility.visible)
      return failure("NotVisible","exact-frame-not-visible",
        "The exact EPUB frame is not visible in the reading viewport.",
        {exactFrameCurrent:true,attached:true,hiddenBy:frameVisibility.reason});
    let viewportRect;
    let frameVisibleRects;
    try{
      viewportRect=numericRect(this.surface.getBoundingClientRect());
      if(!positiveRect(viewportRect))
        return failure("Unobservable","exact-frame-geometry-unavailable",
          "The reading viewport geometry is unavailable.",
          {exactFrameCurrent:true,attached:true});
      const viewportElements=Array.from(iframe.getClientRects?.()??[]).map(numericRect);
      if(!viewportElements.some(positiveRect))
        return failure("NotVisible","exact-frame-not-visible",
          "The exact EPUB frame is not visible in the reading viewport.",
          {exactFrameCurrent:true,attached:true});
      frameVisibleRects=viewportElements.map(value=>intersectRects(viewportRect,value))
        .filter(positiveRect);
    }
    catch{
      return failure("Unobservable","exact-frame-geometry-unavailable",
        "The exact EPUB frame geometry is unavailable.",
        {exactFrameCurrent:true,attached:true});
    }
    if(!frameVisibleRects?.length)
      return failure("NotVisible","exact-frame-not-visible",
        "The exact EPUB frame is not visible in the reading viewport.",
        {exactFrameCurrent:true,attached:true,
          readingViewportRect:rectEvidence(viewportRect)});
    const frameEvidence={...baseEvidence,exactFrameCurrent:true,attached:true,
      readingViewportRect:rectEvidence(viewportRect),
      exactFrameRect:rectEvidence(iframe.getBoundingClientRect()),
      exactFrameVisibleIntersection:rectEvidence(frameVisibleRects[0])};
    if(!requestedFragments.length)
      return {status:"ConfirmedVisible",source:"active-frame-visible",
        evidence:frameEvidence,legacyLocatorEqualityRequired:false};
    let document;
    try{document=iframe.contentDocument??iframe.contentWindow?.document;}
    catch{document=null;}
    if(!document)
      return {status:"Unobservable",code:"exact-frame-document-unavailable",
        reason:"The exact EPUB frame document is unavailable.",evidence:frameEvidence};
    const anchorEvidence=[];
    for(const requestedFragment of requestedFragments){
      const parsedFragment=(()=>{try{return decodeURIComponent(requestedFragment);}
        catch{return requestedFragment;}})();
      let anchor=document.getElementById(parsedFragment)
        ??document.getElementById(requestedFragment);
      if(!anchor){
        try{
          const named=document.getElementsByName(parsedFragment);
          anchor=named?.[0]??document.getElementsByName(requestedFragment)?.[0]??null;
        }
        catch{anchor=null;}
      }
      if(!anchor)
        return {status:"Unobservable",code:"exact-anchor-unavailable",
          reason:"The exact target anchor is unavailable in the active EPUB frame.",
          evidence:{...frameEvidence,anchorId:requestedFragment}};
      const anchorVisibility=renderedVisibility(anchor);
      if(anchorVisibility.unknown)
        return {status:"Unobservable",code:"exact-anchor-style-unavailable",
          reason:"The exact target anchor visibility is unavailable.",
          evidence:{...frameEvidence,anchorId:requestedFragment}};
      if(!anchorVisibility.visible)
        return {status:"NotVisible",code:"exact-anchor-not-visible",
          reason:"The exact target anchor is not visible in the active reading viewport.",
          evidence:{...frameEvidence,anchorId:requestedFragment,
            hiddenBy:anchorVisibility.reason}};
      let anchorClientRects;
      let translatedAnchorRects;
      try{
        anchorClientRects=Array.from(anchor.getClientRects?.()??[]).map(numericRect)
          .filter(positiveRect);
        if(!anchorClientRects.length)
          return {status:"NotVisible",code:"exact-anchor-not-visible",
            reason:"The exact target anchor is not visible in the active reading viewport.",
            evidence:{...frameEvidence,anchorId:requestedFragment}};
        const outer=iframe.getBoundingClientRect();
        translatedAnchorRects=anchorClientRects.map(raw=>({
          left:Number(outer.left)+raw.left,
          top:Number(outer.top)+raw.top,
          right:Number(outer.left)+raw.right,
          bottom:Number(outer.top)+raw.bottom,
          width:raw.width,
          height:raw.height}));
      }
      catch{
        return {status:"Unobservable",code:"exact-anchor-geometry-unavailable",
          reason:"The exact target anchor geometry is unavailable.",
          evidence:{...frameEvidence,anchorId:requestedFragment}};
      }
      const anchorVisibleIntersections=translatedAnchorRects
        .flatMap(anchorRect=>frameVisibleRects.map(frameRect=>intersectRects(frameRect,anchorRect)))
        .filter(positiveRect);
      const anchorVisible=anchorVisibleIntersections.length>0;
      anchorEvidence.push({requestedFragment,anchorVisible,
        anchorRects:translatedAnchorRects.map(rectEvidence),
        visibleIntersection:anchorVisible?rectEvidence(anchorVisibleIntersections[0]):null});
      if(!anchorVisible)
        return {status:"NotVisible",code:"exact-anchor-not-visible",
          reason:"The exact target anchor is not visible in the active reading viewport.",
          evidence:{...frameEvidence,anchorId:requestedFragment,anchors:anchorEvidence}};
    }
    return {status:"ConfirmedVisible",source:"active-frame-anchor-visible",
      evidence:{...frameEvidence,anchorId:requestedFragments[0],
        anchorVisible:true,anchors:anchorEvidence},
      legacyLocatorEqualityRequired:false};
  }
  observeTargetViewport(viewport) {
    this.viewportObservationSequence++;
    const pending=this.pendingTargetObservation;
    if(!pending)return;
    if(pending.operation==="toc"){
      const evaluated=this.evaluateTargetFrame(pending.target);
      pending.lastObservation=evaluated;
      if(pending.requestAccepted===true&&evaluated.status==="ConfirmedVisible")
        this.completeTargetObservation(pending.token,evaluated);
      else if(pending.requestAccepted===true)
        this.scheduleExactFrameInspection(pending.token);
      return;
    }
    const evaluated=this.evaluateTargetViewport(pending.target,viewport);
    pending.lastObservation=evaluated;
    if(evaluated.status==="ConfirmedVisible")this.completeTargetObservation(pending.token,evaluated);
  }
  inspectPendingExactTarget(token) {
    const pending=this.pendingTargetObservation;
    if(!pending||pending.token!==token||pending.requestAccepted!==true)return;
    const evaluated=this.evaluateTargetFrame(pending.target);
    pending.lastObservation=evaluated;
    if(evaluated.status==="ConfirmedVisible")this.completeTargetObservation(token,evaluated);
    else this.scheduleExactFrameInspection(token);
  }
  cancelExactFrameInspection(pending) {
    if(pending?.exactFrameAnimationRequest==null)return;
    const view=this.surface?.ownerDocument?.defaultView;
    try{view?.cancelAnimationFrame?.(pending.exactFrameAnimationRequest);}
    catch{}
    pending.exactFrameAnimationRequest=null;
  }
  scheduleExactFrameInspection(token) {
    const pending=this.pendingTargetObservation;
    if(!pending||pending.token!==token||pending.requestAccepted!==true
      ||pending.exactFrameAnimationRequest!=null
      ||Date.now()>=pending.observationDeadlineMs)return;
    const view=this.surface?.ownerDocument?.defaultView;
    if(typeof view?.requestAnimationFrame!=="function")return;
    try{
      pending.exactFrameAnimationRequest=view.requestAnimationFrame(()=>{
        const current=this.pendingTargetObservation;
        if(!current||current.token!==token)return;
        current.exactFrameAnimationRequest=null;
        if(Date.now()>=current.observationDeadlineMs)return;
        this.inspectPendingExactTarget(token);
      });
    }
    catch{pending.exactFrameAnimationRequest=null;}
  }
  inspectPendingTargetViewport(token) {
    const pending=this.pendingTargetObservation;
    if(!pending||pending.token!==token)return;
    if(pending.operation==="toc"){
      this.inspectPendingExactTarget(token);
      return;
    }
    if(!this.navigator?.viewport||this.viewportObservationSequence<=pending.viewportSequenceAtStart)return;
    const evaluated=this.evaluateTargetViewport(pending.target,this.navigator.viewport);
    pending.lastObservation=evaluated;
    if(evaluated.status==="ConfirmedVisible")this.completeTargetObservation(token,evaluated);
  }
  async requestAndConfirm(saved,operation) {
    const locator=this.validate(saved);
    const {token,promise:observationPromise}=this.beginTargetObservation(saved,operation);
    let requestAccepted;
    try {
      requestAccepted=await new Promise(resolve=>this.navigator.go(locator,false,resolve));
    } catch(error) {
      this.cancelTargetObservation("navigation-threw");
      throw error;
    }
    const pending=this.pendingTargetObservation;
    if(pending?.token===token)pending.requestAccepted=requestAccepted;
    if(!requestAccepted) {
      this.completeTargetObservation(token,{status:"Rejected",reason:"Readium rejected the navigation request."});
      return {requestAccepted:false,observation:await observationPromise};
    }
    this.inspectPendingTargetViewport(token);
    const observation=await observationPromise;
    return {requestAccepted:true,observation};
  }
  locator(){return {format:"epub",readium:this.navigator.currentLocator.serialize()};}
  async go(saved){const l=this.validate(saved);await new Promise((resolve,reject)=>this.navigator.go(l,false,ok=>ok?resolve():reject(Error("Readium locator rejected"))));}
  async confirmExactFrameTarget(target) {
    let last=this.evaluateTargetFrame(target);
    if(last.status==="ConfirmedVisible")return last;
    const view=this.surface?.ownerDocument?.defaultView;
    if(typeof view?.requestAnimationFrame!=="function")return last;
    const deadline=Date.now()+this.targetObservationTimeoutMs;
    await new Promise(resolve=>{
      let done=false,animationRequest=null;
      const finish=()=>{
        if(done)return;
        done=true;
        clearTimeout(deadlineTimer);
        if(animationRequest!=null)view.cancelAnimationFrame?.(animationRequest);
        resolve();
      };
      const deadlineTimer=setTimeout(finish,Math.max(0,deadline-Date.now()));
      const inspect=()=>{
        if(done)return;
        last=this.evaluateTargetFrame(target);
        if(last.status==="ConfirmedVisible"||Date.now()>=deadline){finish();return;}
        animationRequest=view.requestAnimationFrame(inspect);
      };
      inspect();
    });
    return last;
  }
  async goWithEvidence(saved) {
    const target=this.targetFromLocator(saved);
    const navigation=await this.requestAndConfirm(saved,"named-bookmark");
    const exact=target.fragments.length?await this.confirmExactFrameTarget(target):null;
    const observation=exact??navigation.observation;
    const actual=this.locator();
    const matched=navigation.requestAccepted===true
      &&observation.status==="ConfirmedVisible"
      &&(target.fragments.length===0||observation.source==="active-frame-anchor-visible")
      &&actual.readium?.href===target.href;
    return {requestAccepted:navigation.requestAccepted,actual,matched,
      observation,target};
  }
  async goToc(item){
    if(!item||typeof item.href!=="string")throw Error("Invalid TOC item");
    const hash=item.href.indexOf("#");
    const href=hash<0?item.href:item.href.slice(0,hash);
    const fragment=hash<0?null:item.href.slice(hash+1);
    if(!this.spine.has(href))throw Error("TOC target outside fixture spine");
    const candidates=this.positions.filter(value=>value.href===href);
    if(!candidates.length)throw Error("TOC target has no registered position");
    const target=fragment
      ?candidates.find(value=>(value.locations?.fragments??[]).includes(fragment))
      :candidates[0];
    if(!target)throw Error("TOC fragment has no registered position");
    const serialized=target.serialize();
    const navigation=await this.requestAndConfirm({format:"epub",readium:serialized},"toc");
    if(navigation.observation.status!=="ConfirmedVisible")
      return {title:item.title??null,requestedHref:item.href,target:serialized,
        actual:this.locator(),matched:false,requestAccepted:navigation.requestAccepted,
        observation:navigation.observation};
    const actual=this.locator();
    const matched=navigation.requestAccepted
      &&actual.readium?.href===href
      &&navigation.observation.status==="ConfirmedVisible";
    return {title:item.title??null,requestedHref:item.href,target:serialized,actual,matched,
      requestAccepted:navigation.requestAccepted,observation:navigation.observation};
  }
  async next(delta){await new Promise((resolve,reject)=>this.navigator[delta>0?"goForward":"goBackward"](false,ok=>ok?resolve():reject(Error("EPUB boundary or navigation failure"))));}
  async setReadingPreferences(values){
    if(!Number.isFinite(values?.fontSize)||values.fontSize<=0)throw Error("Invalid EPUB font size");
    if(typeof values?.scroll!=="boolean")throw Error("Invalid EPUB layout");
    const colorScheme=values?.colorScheme??this.preferences.colorScheme;
    const colors=readingColorSchemes[colorScheme];
    if(!colors)throw Error("Invalid EPUB color scheme");
    const before=this.locator();
    const locator=this.validate(before);
    const {token,promise:observationPromise}=this.beginTargetObservation(before,"reading-preferences");
    this.preferences={fontSize:values.fontSize,scroll:values.scroll,colorScheme,...colors};
    try {await this.navigator.submitPreferences(new EpubPreferences(readiumPreferences(this.preferences)));}
    catch(error){this.cancelTargetObservation("preference-update-threw");throw error;}
    const afterPreferences=this.locator();
    let requestAccepted;
    try{requestAccepted=await new Promise(resolve=>this.navigator.go(locator,false,resolve));}
    catch(error){this.cancelTargetObservation("reposition-threw");throw error;}
    const pending=this.pendingTargetObservation;
    if(pending?.token===token)pending.requestAccepted=requestAccepted;
    if(!requestAccepted)this.completeTargetObservation(token,{status:"Rejected",
      reason:"Readium rejected the semantic-position request after applying reading preferences."});
    else {
      this.inspectPendingTargetViewport(token);
    }
    const observation=await observationPromise;
    const after=this.locator();
    return {requested:{...this.preferences},before,afterPreferences,after,
      requestAccepted,observation,
      positionPreserved:requestAccepted&&observation.status==="ConfirmedVisible"};
  }
  async setZoom(value){return this.setReadingPreferences({fontSize:value,scroll:this.preferences.scroll,colorScheme:this.preferences.colorScheme});}
  async dispose(){this.cancelTargetObservation("reader-disposed");await this.navigator?.destroy();this.fetcher?.close();this.surface.replaceChildren();}
}
