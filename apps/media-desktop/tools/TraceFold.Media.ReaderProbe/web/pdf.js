import * as pdfjs from "/vendor/pdfjs/build/pdf.mjs";
import {
  assemblePageText,
  buildPdfTextIndex,
  pageTextState,
  searchPdfTextIndex,
} from "/app/pdf-text-index.js";
pdfjs.GlobalWorkerOptions.workerSrc = "/vendor/pdfjs/build/pdf.worker.mjs";

function rect(value) {
  if (!value) return null;
  const left = Number(value.left ?? value.x ?? 0);
  const top = Number(value.top ?? value.y ?? 0);
  const width = Number(value.width ?? 0);
  const height = Number(value.height ?? 0);
  if (![left, top, width, height].every(Number.isFinite)) return null;
  return {left,top,width,height,right:left + width,bottom:top + height};
}
function positive(value) {
  return Boolean(value && value.width > 0 && value.height > 0);
}
function intersect(left, right) {
  if (!left || !right) return null;
  const result = {
    left: Math.max(left.left, right.left),
    top: Math.max(left.top, right.top),
    right: Math.min(left.right, right.right),
    bottom: Math.min(left.bottom, right.bottom),
  };
  result.width = Math.max(0, result.right - result.left);
  result.height = Math.max(0, result.bottom - result.top);
  return positive(result) ? result : null;
}

export class PdfReader {
  constructor(surface, fixture, emit, status) { Object.assign(this, {surface, fixture, emit, status}); this.pageIndex0=0; this.zoom=1; this.searchIndex=null; }
  async open(locator) {
    this.task=pdfjs.getDocument({ url:this.fixture.url, cMapUrl:"/vendor/pdfjs/cmaps/", cMapPacked:true,
      standardFontDataUrl:"/vendor/pdfjs/standard_fonts/", wasmUrl:"/vendor/pdfjs/wasm/", iccUrl:"/vendor/pdfjs/iccs/",
      useWorkerFetch:true, isEvalSupported:false, enableXfa:false, useSystemFonts:true,
      disableAutoFetch:true, disableStream:true });
    this.doc=await this.task.promise; this.labels=await this.doc.getPageLabels();
    this.selectionListener=()=>this.selection(); document.addEventListener("selectionchange",this.selectionListener);
    await this.go(locator ?? {pageIndex0:0,zoom:1});
    return {engine:"PDF.js",version:pdfjs.version,pages:this.doc.numPages,pageLabels:this.labels,
      cjkFontScope:"CMaps packaged; nonembedded CJK uses installed font fallback; visual fidelity awaits operator"};
  }
  async go(locator) {
    if(!Number.isInteger(locator.pageIndex0)||locator.pageIndex0<0||locator.pageIndex0>=this.doc.numPages) throw Error("Invalid PDF pageIndex0");
    if(locator.zoom!==undefined&&(!Number.isFinite(locator.zoom)||locator.zoom<.5||locator.zoom>2)) throw Error("Invalid PDF zoom");
    this.pageIndex0=locator.pageIndex0; this.zoom=locator.zoom??this.zoom;
    await this.render();
  }
  async render() {
    this.renderTask?.cancel(); this.textLayer?.cancel(); this.page?.cleanup();
    this.page=await this.doc.getPage(this.pageIndex0+1);
    this.viewport=this.page.getViewport({scale:this.zoom});
    const page=document.createElement("div"); page.className="pdf-page";
    page.style.width=`${this.viewport.width}px`; page.style.height=`${this.viewport.height}px`;
    page.style.setProperty("--scale-factor",this.zoom); page.style.setProperty("--user-unit",this.viewport.userUnit??1);
    page.style.setProperty("--total-scale-factor",this.zoom*(this.viewport.userUnit??1));
    const canvas=document.createElement("canvas"), layer=document.createElement("div"); layer.className="textLayer";
    const ratio=Math.min(window.devicePixelRatio||1,2);
    canvas.width=Math.ceil(this.viewport.width*ratio); canvas.height=Math.ceil(this.viewport.height*ratio);
    canvas.style.width=`${this.viewport.width}px`;canvas.style.height=`${this.viewport.height}px`;
    page.append(canvas,layer);this.surface.replaceChildren(page); this.pageElement=page;
    this.renderTask=this.page.render({canvas,canvasContext:canvas.getContext("2d"),viewport:this.viewport,transform:ratio===1?null:[ratio,0,0,ratio,0,0]});
    await this.renderTask.promise;
    const text=await this.page.getTextContent();
    this.textLayer=new pdfjs.TextLayer({textContentSource:text,container:layer,viewport:this.viewport});
    await this.textLayer.render();
    this.currentPageText=assemblePageText(text.items);
    this.textState=pageTextState(text.items);
    this.emit("locator",{locator:this.locator(),textState:this.textState,textItems:text.items.length,canvas:{width:canvas.width,height:canvas.height}});
    this.status(`PDF pageIndex0=${this.pageIndex0}; pageNumber1=${this.pageIndex0+1}; label=${JSON.stringify(this.labels?.[this.pageIndex0]??null)}; ${this.textState}; ${this.zoom*100}%`);
  }
  locator() { return {format:"pdf",pageIndex0:this.pageIndex0,pageNumber1:this.pageIndex0+1,
    pageLabel:this.labels?.[this.pageIndex0]??null,zoom:this.zoom,rotation:this.viewport?.rotation??0}; }
  async goWithEvidence(saved) {
    await this.go(saved);
    const actual=this.locator();
    const page=this.pageElement;
    const canvas=page?.querySelector?.("canvas");
    const pageRect=rect(page?.getBoundingClientRect?.());
    const surfaceRect=rect(this.surface?.getBoundingClientRect?.());
    const pageClientRects=Array.from(page?.getClientRects?.()??[]).map(rect);
    const canvasClientRects=Array.from(canvas?.getClientRects?.()??[]).map(rect);
    const style=page?.ownerDocument?.defaultView?.getComputedStyle?.(page)??null;
    const canvasStyle=canvas?.ownerDocument?.defaultView?.getComputedStyle?.(canvas)??null;
    const styleVisible=value=>{
      const computed=value?.ownerDocument?.defaultView?.getComputedStyle?.(value);
      return computed&&computed.display!=="none"&&computed.visibility!=="hidden"
        &&computed.visibility!=="collapse"&&Number(computed.opacity||1)>0;
    };
    const visibleIntersection=(surfaceRect?pageClientRects:[]).map(value=>intersect(surfaceRect,value)).find(Boolean)??null;
    const matched=Boolean(
      actual.pageIndex0===saved.pageIndex0
      &&actual.zoom===this.zoom
      &&(saved.rotation===undefined||actual.rotation===saved.rotation)
      &&page?.isConnected!==false
      &&this.surface?.contains?.(page)
      &&positive(pageRect)
      &&positive(canvasClientRects[0])
      &&canvas?.width>0&&canvas?.height>0
      &&styleVisible(page)&&styleVisible(canvas)
      &&positive(visibleIntersection));
    return {
      requestAccepted:true,
      actual,
      matched,
      observation:{
        status:matched?"ConfirmedVisible":"NotVisible",
        source:matched?"rendered-pdf-page":"rendered-pdf-page-unconfirmed",
        evidence:{
          requestedPageIndex0:saved.pageIndex0,
          pageIndex0:actual.pageIndex0,
          pageAttached:page?.isConnected!==false&&this.surface?.contains?.(page),
          pageRect,
          surfaceRect,
          pageClientRects,
          canvasClientRects,
          canvasPixels:{width:canvas?.width??0,height:canvas?.height??0},
          visibleIntersection,
          pageVisibility:{display:style?.display??null,visibility:style?.visibility??null,opacity:style?.opacity??null},
          canvasVisibility:{display:canvasStyle?.display??null,visibility:canvasStyle?.visibility??null,opacity:canvasStyle?.opacity??null},
        },
      },
    };
  }
  async next(delta) { const index=Math.min(this.doc.numPages-1,Math.max(0,this.pageIndex0+delta));await this.go({pageIndex0:index}); }
  async setZoom(value) {this.zoom=value;await this.render();}
  async searchText(query) {
    if(!this.searchIndex)this.searchIndex=await buildPdfTextIndex(this.doc,this.labels);
    return searchPdfTextIndex(this.searchIndex,query);
  }
  selection() {
    const s=document.getSelection(); if(!s?.rangeCount||!s.toString()||!this.pageElement?.contains(s.anchorNode)||!this.pageElement.contains(s.focusNode)) return;
    const bounds=this.pageElement.getBoundingClientRect();
    const rects=Array.from(s.getRangeAt(0).getClientRects()).slice(0,32).map(r=>({x:(r.x-bounds.x)/bounds.width,
      y:(r.y-bounds.y)/bounds.height,width:r.width/bounds.width,height:r.height/bounds.height}));
    this.emit("selection",{locator:this.locator(),locatorSource:"selection.currentLocation",
      locatorCapability:"page+zoom+rotation",text:s.toString().slice(0,2000),normalizedRects:rects,
      coordinates:"page viewport normalized before device pixel ratio; no OCR"});
  }
  async dispose() {document.removeEventListener("selectionchange",this.selectionListener);this.renderTask?.cancel();this.textLayer?.cancel();this.searchIndex=null;this.currentPageText="";await this.task?.destroy();pdfjs.TextLayer.cleanup();this.surface.replaceChildren();}
}
