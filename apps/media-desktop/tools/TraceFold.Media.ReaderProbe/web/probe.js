import {PdfReader} from "/app/pdf.js";
import {EpubReader} from "/app/epub.js";
import {renderToc} from "/app/toc.js";
import {
  describePdfTextMatchLocation,
  navigatePdfTextHit,
  renderPdfTextSearchResults,
} from "/app/pdf-text-index.js";
import {
  addNamedBookmark,
  filterBookmarks,
  readBookmarkDocument,
  renameNamedBookmark,
  removeNamedBookmark,
} from "/app/bookmarks.js";

const $=id=>document.getElementById(id), config=await (await fetch("/app/config.json")).json();
let reader, fixture, saved, savedSelection, pdfSearch, readerGeneration=0, busy=false, timedOut=false;
function send(kind,data,content=fixture){window.chrome.webview.postMessage({schemaVersion:1,sessionId:config.sessionId,kind,
  contentId:content?.id??"shell",version:content?.version??"shell",data});}
function status(text){$("status").textContent=text;}
function setOperationResult(text,state="info"){const node=$("operation-result");if(!node)return;node.textContent=text;node.dataset.state=state;}
function shortVersion(value){return value?String(value).slice(0,12):"unknown";}
function fixtureLabel(value){return value?`${value.id}@${shortVersion(value.version)}`:"none";}
function describeLocator(locator){if(!locator)return "none";
  if(locator.format==="pdf")return `PDF pageIndex0=${locator.pageIndex0}, pageNumber1=${locator.pageNumber1}, zoom=${locator.zoom}, rotation=${locator.rotation}`;
  if(locator.format==="epub"){const readium=locator.readium??{},locations=readium.locations??{},fragments=locations.fragments??[];
    return `EPUB href=${readium.href??"missing"}, fragments=${fragments.length?fragments.join("+"):"none"}, position=${locations.position??"none"}, progression=${locations.progression??"none"}`;}
  return JSON.stringify(locator);}
function locatorMatches(expected,actual){if(!expected||!actual||expected.format!==actual.format)return false;
  if(expected.format==="pdf")return expected.pageIndex0===actual.pageIndex0&&expected.zoom===actual.zoom&&expected.rotation===actual.rotation;
  if(expected.format==="epub"){const a=expected.readium??{},b=actual.readium??{},al=a.locations??{},bl=b.locations??{};
    return a.href===b.href&&JSON.stringify(al.fragments??[])===JSON.stringify(bl.fragments??[])
      &&al.position===bl.position&&al.progression===bl.progression;}
  return false;}
function selectionLocatorMatches(expected,actual){if(!expected||!actual||expected.format!==actual.format)return false;
  if(expected.format==="pdf")return locatorMatches(expected,actual);
  if(expected.format==="epub"){const a=expected.readium??{},b=actual.readium??{},al=a.locations??{},bl=b.locations??{};
    if(!a.href||a.href!==b.href)return false;
    if(Array.isArray(al.fragments)&&al.fragments.length>0
      &&JSON.stringify(al.fragments)!==JSON.stringify(bl.fragments??[]))return false;
    if(Number.isInteger(al.position)&&al.position!==bl.position)return false;
    if(typeof al.progression==="number"&&Number.isFinite(al.progression)&&al.progression!==bl.progression)return false;
    return true;}
  return false;}
function updateCaptureState(){const selected=config.fixtures.find(f=>f.id===$("fixture").value);const node=$("capture-state");
  if(!node)return;let text="Capture: none — open a fixture, navigate to the target, then click Capture locator.";
  if(saved){const selectedMatches=selected?.id===saved.contentId&&selected?.version===saved.version;
    const activeMatches=reader&&fixture?.id===saved.contentId&&fixture?.version===saved.version;
    text=`Captured: ${fixtureLabel({id:saved.contentId,version:saved.version})}; ${describeLocator(saved.locator)}. Selected: ${fixtureLabel(selected)} (${selectedMatches?"bound":"different"}). Active reader: ${reader?`${fixtureLabel(fixture)} (${activeMatches?"bound":"different"})`:"none"}.`;}
  node.textContent=text;}
function updateSelectionState(){const node=$("selection-state");if(!node)return;
  if(!savedSelection){node.dataset.state="none";
    node.textContent="Selection: none — select synthetic text in the active PDF text layer or EPUB frame.";return;}
  const selected=config.fixtures.find(f=>f.id===$("fixture").value);
  const selectedMatches=selected?.id===savedSelection.contentId&&selected?.version===savedSelection.version;
  const activeMatches=reader&&fixture?.id===savedSelection.contentId&&fixture?.version===savedSelection.version;
  node.dataset.state="captured";
  node.textContent=`Selected text: ${savedSelection.text}; ${describeLocator(savedSelection.locator)}. Source: ${savedSelection.locatorSource}; capability: ${savedSelection.locatorCapability}. Selected: ${fixtureLabel({id:savedSelection.contentId,version:savedSelection.version})} (${selectedMatches?"bound":"different"}). Active reader: ${reader?`${fixtureLabel(fixture)} (${activeMatches?"bound":"different"})`:"none"}. Restore records this locator; exact text highlight is not restored.`;}
function bookmarkTarget(){return config.fixtures.find(f=>f.id===$("fixture").value);}
function bookmarksForTarget(target){return filterBookmarks(readBookmarkDocument(window.localStorage).bookmarks,target.id,target.version);}
function selectedBookmark(){const target=bookmarkTarget(),id=$("bookmark-list").value;
  if(!target||!id)throw Error("Choose a saved bookmark for the selected fixture");
  const bookmark=bookmarksForTarget(target).find(value=>value.id===id);
  if(!bookmark)throw Error("The selected bookmark is stale or belongs to another fixture version");
  return {target,bookmark};}
function syncBookmarkControls(){
  const locked=busy||timedOut,add=$("bookmark-add"),list=$("bookmark-list"),restore=$("bookmark-restore"),rename=$("bookmark-rename"),remove=$("bookmark-remove"),reload=$("bookmark-reload-shell");
  if(!add)return;
  const hasSelection=Boolean(list?.value);
  const hasRealOptions=Boolean(list&&[...list.options].some(option=>option.value));
  add.disabled=locked||!reader;
  list.disabled=locked||!hasRealOptions;
  restore.disabled=locked||!reader||!hasSelection;
  rename.disabled=locked||!hasSelection;
  remove.disabled=locked||!hasSelection;
  reload.disabled=locked;
}
function refreshBookmarkList(message=null,preferredId=""){
  const list=$("bookmark-list"),state=$("bookmark-state");
  if(!list||!state)return;
  const target=bookmarkTarget();
  list.replaceChildren();
  $("bookmark-rename-name").value="";
  if(!target){state.dataset.state="none";state.textContent="Select a fixture to view its named bookmarks.";syncBookmarkControls();return;}
  let bookmarks;
  try{bookmarks=bookmarksForTarget(target);}
  catch(error){state.dataset.state="failed";state.textContent=`Bookmarks unavailable: ${error.message}`;syncBookmarkControls();return;}
  if(bookmarks.length===0){
    const option=document.createElement("option");option.value="";option.textContent="No saved bookmarks for this fixture version";list.append(option);
    state.dataset.state="none";state.textContent=`No named bookmarks for ${fixtureLabel(target)} in this Run's retained ReaderProbe profile.`;
  }else{
    for(const bookmark of bookmarks){const option=document.createElement("option");option.value=bookmark.id;
      option.textContent=`${bookmark.name} — ${bookmark.locatorSummary}`;list.append(option);}
    if(preferredId&&bookmarks.some(bookmark=>bookmark.id===preferredId))list.value=preferredId;
    state.dataset.state="ready";
    state.textContent=`${bookmarks.length} named ${bookmarks.length===1?"bookmark":"bookmarks"} for ${fixtureLabel(target)}. Stored only in this Run's ReaderProbe profile.`;
  }
  if(message){state.textContent=message;}
  const selected=list.value?bookmarksForTarget(target).find(value=>value.id===list.value):null;
  $("bookmark-rename-name").value=selected?.name??"";
  syncBookmarkControls();
}
async function saveCurrentBookmark(){
  if(!reader||!fixture)throw Error("Open a fixture before adding a bookmark");
  const target=selectedFixture();validateActiveTarget(target);
  const active=reader,generation=readerGeneration,locator=active.locator();
  if(reader!==active||generation!==readerGeneration||fixture?.id!==target.id||fixture?.version!==target.version)
    throw Error("The active reader changed before the bookmark could be saved");
  if(!locator)throw Error("The active reader did not return a locator");
  const bookmark=addNamedBookmark(window.localStorage,{name:$("bookmark-name").value,contentId:target.id,
    version:target.version,locator,locatorSummary:describeLocator(locator)});
  $("bookmark-name").value="";
  refreshBookmarkList(null,bookmark.id);
  const message=`Saved bookmark "${bookmark.name}" at the current first reported locator: ${bookmark.locatorSummary}. This is reader.locator(), not the last TOC request.`;
  setOperationResult(message,"captured");
  send("ready",{state:"NamedBookmarkSaved",bookmarkId:bookmark.id,contentId:target.id,version:target.version,
    locator:bookmark.locator,locatorSummary:bookmark.locatorSummary,locatorSource:"reader.locator"});
}
async function restoreSelectedBookmark(){
  if(!reader||!fixture)throw Error("Open the fixture for the saved bookmark first");
  const {target,bookmark}=selectedBookmark();validateActiveTarget(target);
  const active=reader,generation=readerGeneration,expected=bookmark.locator;
  const navigation=typeof active.goWithEvidence==="function"
    ?await active.goWithEvidence(expected)
    :{requestAccepted:null,actual:await active.go(expected),matched:null,observation:null};
  if(reader!==active||generation!==readerGeneration||fixture?.id!==target.id||fixture?.version!==target.version)
    throw Error("The active reader changed before bookmark restore completed; the stale result was discarded");
  const actual=navigation.actual??active.locator();
  const matched=navigation.matched??locatorMatches(expected,actual);
  send("locator",{operation:"restore-named-bookmark",bookmarkId:bookmark.id,name:bookmark.name,
    contentId:target.id,version:target.version,expected,actual,matched,locatorSource:"reader.locator",
    requestAccepted:navigation.requestAccepted??null,observation:navigation.observation??null});
  if(!matched){const message=`Bookmark restore mismatch for "${bookmark.name}". Expected ${describeLocator(expected)}; actual ${describeLocator(actual)}.`;
    setOperationResult(message,"failed");send("ready",{state:"NamedBookmarkRestoreMismatch",bookmarkId:bookmark.id,expected,actual,
      requestAccepted:navigation.requestAccepted??null,observation:navigation.observation??null,error:message});return;}
  const confirmation=navigation.observation?.source??(expected.format==="pdf"?"rendered-pdf-page":"active-frame");
  const message=`Restored bookmark "${bookmark.name}". Saved source: reader.locator() (the current first reported locator at save time), ${describeLocator(bookmark.locator)}. Confirmation source: ${confirmation}; actual first reported locator after restore: ${describeLocator(actual)}.`;
  setOperationResult(message,"passed");
  send("ready",{state:"NamedBookmarkRestored",bookmarkId:bookmark.id,expected,actual,
    locatorSource:"reader.locator",requestAccepted:navigation.requestAccepted??null,observation:navigation.observation??null});
}
function removeSelectedBookmark(){
  const {target,bookmark}=selectedBookmark();
  const removed=removeNamedBookmark(window.localStorage,target.id,target.version,bookmark.id);
  refreshBookmarkList(`Removed bookmark "${removed.name}" for ${fixtureLabel(target)}.`);
  setOperationResult(`Removed bookmark "${removed.name}" for ${fixtureLabel(target)}.`,"info");
  send("ready",{state:"NamedBookmarkRemoved",bookmarkId:removed.id,contentId:target.id,version:target.version});
}
function renameSelectedBookmark(){
  const {target,bookmark}=selectedBookmark();
  const renamed=renameNamedBookmark(window.localStorage,target.id,target.version,bookmark.id,$("bookmark-rename-name").value);
  refreshBookmarkList(null,renamed.id);
  const message=`Renamed bookmark "${bookmark.name}" to "${renamed.name}". Locator, order and fixture version were retained.`;
  setOperationResult(message,"info");
  send("ready",{state:"NamedBookmarkRenamed",bookmarkId:renamed.id,contentId:target.id,version:target.version,
    previousName:bookmark.name,name:renamed.name,locatorSummary:renamed.locatorSummary});
}
function resetPdfSearch(message="Open a text PDF to search its extractable text layer. OCR is not run."){
  pdfSearch=undefined;$("pdf-search-results").replaceChildren();$("pdf-search-state").textContent=message;}
function pdfSearchSummary(result,opened=null){
  const noText=result.noTextPages===1?"1 page has no extractable text layer":`${result.noTextPages} pages have no extractable text layer`;
  const ocrNote=result.noTextPages===0?"OCR was not run.":"OCR was not run on those pages.";
  const base=result.matchPageCount===0
    ?`No text-layer matches for ${JSON.stringify(result.query)} across ${result.pages} physical pages. ${noText}; ${ocrNote}`
    :`${result.matchPageCount} physical ${result.matchPageCount===1?"page":"pages"} match ${JSON.stringify(result.query)}. ${noText}; ${ocrNote} Page labels are display-only.`;
  return opened?`${base} Opened ${describePdfTextMatchLocation(opened.hit)}; the expected search text is present in the rendered text layer.` : base;}
function emitReaderEvent(kind,data,source,generation,instance){
  if(generation!==readerGeneration||reader!==instance)return;
  if(kind==="selection"){savedSelection={contentId:source.id,version:source.version,text:data.text,
    locator:data.locator,locatorSource:data.locatorSource??"selection.currentLocation",
    locatorCapability:data.locatorCapability??(source.type==="pdf"?"page+zoom+rotation":"unknown")};updateSelectionState();}
  send(kind,data,source);}
function bound(promise){let timer;return Promise.race([promise,new Promise((_,reject)=>{timer=setTimeout(()=>{timedOut=true;reject(Error("30-second probe observation timeout; stop this item and preserve evidence"));},30000);})]).finally(()=>clearTimeout(timer));}
async function action(fn){if(busy)return;busy=true;document.querySelectorAll("button,select,input").forEach(control=>control.disabled=true);
 try{await bound(fn());}catch(e){status(`Failed/Unsupported: ${e.message}`);setOperationResult(`Action failed: ${e.message}`,"failed");send("ready",{state:"FailedOrUnsupported",error:String(e.message).slice(0,1500)});}
 finally{busy=false;document.querySelectorAll("button,select,input").forEach(control=>control.disabled=timedOut);syncReaderControls();updateCaptureState();updateSelectionState();}}
async function close(){readerGeneration++;const active=reader;reader=undefined;fixture=undefined;pdfSearch=undefined;if(active)await active.dispose();$("surface").replaceChildren();resetToc();resetPdfSearch();syncReaderControls();updateCaptureState();}
function selectedFixture(){const target=config.fixtures.find(f=>f.id===$("fixture").value);if(!target)throw Error("Select a registered fixture");return target;}
function resetToc(message="Open an EPUB to load its real publication TOC."){
  $("toc-tree").replaceChildren();$("toc-state").textContent=message;}
function syncReaderControls(){
  const locked=busy||timedOut,pdf=fixture?.type==="pdf",epub=fixture?.type==="epub";
  $("page").disabled=locked||!pdf;$("go-page").disabled=locked||!pdf;$("zoom").disabled=locked||!pdf;
  $("pdf-search-text").disabled=locked||!pdf;$("search-pdf-text").disabled=locked||!pdf;
  $("epub-font-size").disabled=locked||!epub;$("epub-layout").disabled=locked||!epub;$("epub-color").disabled=locked||!epub;$("apply-epub-preferences").disabled=locked||!epub;
  syncBookmarkControls();}
function presentToc(items){
  if(!Array.isArray(items)||items.length===0){resetToc("This EPUB has no publication TOC entries.");return;}
  const flat=renderToc($("toc-tree"),items,(item)=>action(async()=>{
    if(!reader||fixture?.type!=="epub")throw Error("Open this EPUB before using its table of contents");
    const result=await reader.goToc(item);
    send("locator",{operation:"toc-navigation",requested:item,actual:result.actual,matched:result.matched,
      requestAccepted:result.requestAccepted,observation:result.observation});
    if(!result.matched)throw Error(`TOC target was not confirmed for ${item.title??item.href}; requestAccepted=${result.requestAccepted}; observation=${result.observation?.status??"missing"}: ${result.observation?.reason??"no reason"}; actual ${describeLocator(result.actual)}`);
    const exact=result.observation.evidence?.requestedFragments?.length
      ?`exact anchor ${result.observation.evidence.requestedFragments.map(value=>`#${value}`).join(", ")}`
      :"the exact active chapter frame";
    setOperationResult(`TOC target confirmed by ${exact} in ${item.href}: ${item.title??item.href}. The first reported locator remains ${describeLocator(result.actual)}; source ${result.observation.source}.`,"passed");
  }));
  $("toc-state").textContent=`${flat.length} TOC entries loaded from this EPUB manifest. Activate an entry to navigate to its spine page or anchor.`;}
async function open(target,at){if(!config.fixtures.includes(target))throw Error("Unknown fixture target");await close();fixture=target;
 const source={id:target.id,version:target.version,type:target.type};const generation=++readerGeneration;let instance;
 const emitFromReader=(kind,data)=>emitReaderEvent(kind,data,source,generation,instance);
 instance=fixture.type==="pdf"?new PdfReader($("surface"),fixture,emitFromReader,status):new EpubReader($("surface"),fixture,emitFromReader,status);
 reader=instance;
 const start=performance.now(),detail=await reader.open(at);send("ready",{state:"EngineLoaded_VisualAndSelectionPending",loadElapsedMs:performance.now()-start,...detail});
 if(target.type==="epub"){presentToc(detail.toc);resetPdfSearch("Open a text PDF to search its extractable text layer. OCR is not run.");}
 else{resetToc("Open an EPUB to load its real publication TOC.");resetPdfSearch("PDF ready. Enter 1–128 characters, search, then choose a physical-page result.");}
 updateCaptureState();updateSelectionState();refreshBookmarkList();syncReaderControls();}
function capture(){if(!reader||!fixture)throw Error("Open a fixture first");
 const target=selectedFixture();if(fixture.id!==target.id||fixture.version!==target.version)throw Error(`Active reader is ${fixtureLabel(fixture)}, but selected fixture is ${fixtureLabel(target)}. Open the selected fixture before capturing.`);
 const locator=reader.locator();if(!locator)throw Error("The active reader did not return a locator");
 saved={contentId:fixture.id,version:fixture.version,locator};
 $("locator").value=JSON.stringify(saved,null,2);setOperationResult(`Captured ${describeLocator(locator)}. Leave the target, then use Restore or Dispose/reopen.`,"captured");updateCaptureState();
 send("locator",{operation:"capture",...saved});}
function validateSaved(target){if(!saved)throw Error("No locator captured. Navigate to the target, click Capture locator, then use Restore or Dispose/reopen. The active reader was not disposed.");
 if(saved.contentId!==target?.id||saved.version!==target?.version)throw Error(`Captured locator belongs to another fixture/version. Captured ${fixtureLabel({id:saved.contentId,version:saved.version})}; selected ${fixtureLabel(target)}. The active reader was not disposed.`);}
function validateActiveTarget(target){if(reader&&(!fixture||fixture.id!==target.id||fixture.version!==target.version))throw Error(`Active reader is ${fixtureLabel(fixture)}, but selected fixture is ${fixtureLabel(target)}. The active reader was not disposed.`);}
function observe(){const memory=performance.memory?{usedJSHeapSize:performance.memory.usedJSHeapSize,totalJSHeapSize:performance.memory.totalJSHeapSize,
  jsHeapSizeLimit:performance.memory.jsHeapSizeLimit}:"Unsupported: performance.memory unavailable";
 const resources=performance.getEntriesByType("resource").map(e=>({name:e.name,durationMs:e.duration,transferSize:e.transferSize,decodedBodySize:e.decodedBodySize})).slice(-200);
 const result={memory,resources,limits:"JS heap only when exposed; no renderer/browser total or speed claim. Cross-origin timings may be zero."};
 $("observation").textContent=JSON.stringify(result,null,2);send("ready",{state:"Observation",...result});}
for(const f of config.fixtures){const o=document.createElement("option");o.value=f.id;o.textContent=f.title;$("fixture").append(o);}
$("fixture").onchange=()=>{resetPdfSearch();updateCaptureState();updateSelectionState();refreshBookmarkList();};
$("open").onclick=()=>action(async()=>{await open(selectedFixture());setOperationResult("Open completed. No reopen/restore result is claimed; navigate to a noninitial target and click Capture locator.","info");});
$("close").onclick=()=>action(async()=>{await close();status("Disposed — captured locator, if any, is retained; inspect release separately");
 const message=saved?`Reader disposed. Captured locator is retained for ${fixtureLabel({id:saved.contentId,version:saved.version})}; use Dispose/reopen after selecting that same fixture.`:"Reader disposed. No locator has been captured.";
 setOperationResult(message,saved?"captured":"info");send("ready",{state:"Disposed"});});
$("previous").onclick=()=>action(()=>reader.next(-1));$("next").onclick=()=>action(()=>reader.next(1));
$("go-page").onclick=()=>action(async()=>{if(fixture?.type!=="pdf")throw Error("Unsupported: EPUB has no PDF page number");await reader.go({pageIndex0:Number($("page").value)-1});});
$("zoom").onchange=()=>action(()=>reader.setZoom(Number($("zoom").value)));
$("search-pdf-text").onclick=()=>action(async()=>{if(!reader||fixture?.type!=="pdf")throw Error("Open a PDF before searching its text layer");
 const result=await reader.searchText($("pdf-search-text").value);
 pdfSearch={contentId:fixture.id,version:fixture.version,query:result.query,result};
 renderPdfTextSearchResults($("pdf-search-results"),result,hit=>action(async()=>{
   if(!pdfSearch||!reader||fixture?.id!==pdfSearch.contentId||fixture?.version!==pdfSearch.version)
     throw Error("The PDF text-search result is stale. Open the same PDF and search again.");
   const navigation=await navigatePdfTextHit(reader,hit,pdfSearch.query);
   $("pdf-search-state").textContent=pdfSearchSummary(pdfSearch.result,{hit});
   send("locator",{operation:"pdf-text-search-navigate",query:pdfSearch.query,hit,observation:navigation,
     contentState:reader.textState});
   setOperationResult(`PDF text search opened ${describePdfTextMatchLocation(hit)}. The result text is present in the rendered PDF text layer; this proves a text-layer match, not OCR.`,"passed");
   send("ready",{state:"PdfTextSearchNavigated",query:pdfSearch.query,hit,observation:navigation,
     contentState:reader.textState,ocr:false});
 }));
 $("pdf-search-state").textContent=pdfSearchSummary(result);
 send("ready",{state:"PdfTextSearchCompleted",query:result.query,pages:result.pages,textPages:result.textPages,
   noTextPages:result.noTextPages,matchPageCount:result.matchPageCount,ocr:false,
   hits:result.hits.map(hit=>({pageIndex0:hit.pageIndex0,pageNumber1:hit.pageNumber1,
     pageLabel:hit.pageLabel,labelOccurrences:hit.labelOccurrences,matchCount:hit.matchCount}))});
 setOperationResult(result.matchPageCount===0
   ?"PDF text search completed with no text-layer matches. This does not imply OCR or image recognition."
   :"PDF text search completed. Choose one physical-page result to open it.","info");});
$("apply-epub-preferences").onclick=()=>action(async()=>{if(!reader||fixture?.type!=="epub")throw Error("Open an EPUB before applying reading settings");
 const result=await reader.setReadingPreferences({fontSize:Number($("epub-font-size").value),scroll:$("epub-layout").value==="scroll",colorScheme:$("epub-color").value});
 send("ready",{state:"EpubReadingPreferencesApplied",...result});
 if(!result.positionPreserved)throw Error(`Reading preference semantic position was not observed after reflow. requestAccepted=${result.requestAccepted}; observation=${result.observation?.status??"missing"}: ${result.observation?.reason??"no reason"}; before ${describeLocator(result.before)}; after ${describeLocator(result.after)}`);
 setOperationResult(`EPUB reading settings applied. Font size=${result.requested.fontSize}; layout=${result.requested.scroll?"scroll":"paged"}; color=${result.requested.colorScheme}; the target was confirmed in the post-reflow reported viewport at ${describeLocator(result.after)} (${result.observation.source}).`,"passed");});
$("capture").onclick=()=>action(async()=>capture());
$("bookmark-add").onclick=()=>action(async()=>saveCurrentBookmark());
$("bookmark-restore").onclick=()=>action(async()=>restoreSelectedBookmark());
$("bookmark-rename").onclick=()=>action(async()=>renameSelectedBookmark());
$("bookmark-remove").onclick=()=>action(async()=>removeSelectedBookmark());
$("bookmark-reload-shell").onclick=()=>location.reload();
$("bookmark-list").onchange=()=>{const selected=selectedBookmark();$("bookmark-rename-name").value=selected.bookmark.name;syncBookmarkControls();};
$("restore-selection").onclick=()=>action(async()=>{const target=selectedFixture();
  if(!savedSelection)throw Error("No text selection recorded. Select nonempty synthetic text in the active reader first.");
  if(savedSelection.contentId!==target.id||savedSelection.version!==target.version)throw Error(`Saved selection belongs to ${fixtureLabel({id:savedSelection.contentId,version:savedSelection.version})}; selected ${fixtureLabel(target)}.`);
  validateActiveTarget(target);if(!reader)throw Error("Open the selected fixture and make a text selection first");
  const expected=savedSelection.locator;await reader.go(expected);const actual=reader.locator();const matched=selectionLocatorMatches(expected,actual);
  send("locator",{operation:"restore-selection",expected,actual,matched,selectedText:savedSelection.text,
    locatorSource:savedSelection.locatorSource,locatorCapability:savedSelection.locatorCapability});
  if(!matched){const message=`Selection-location restore mismatch. Expected ${describeLocator(expected)}; actual ${describeLocator(actual)}.`;setOperationResult(message,"failed");send("ready",{state:"SelectionLocationRestoreMismatch",expected,actual,error:message});return;}
  const location=savedSelection.locator.format==="pdf"?"PDF page":
    savedSelection.locatorCapability==="href-only"?"EPUB selected-text chapter":
    `EPUB selected-text location (${savedSelection.locatorCapability}; source ${savedSelection.locatorSource})`;
  setOperationResult(`Selection location restore passed for ${location}: expected ${describeLocator(expected)}; actual ${describeLocator(actual)}. This restores only the supported selection location fields and does not restore an exact text highlight or paragraph.`,"passed");
  send("ready",{state:"SelectionLocationRestored",expected,actual,locatorSource:savedSelection.locatorSource,
    locatorCapability:savedSelection.locatorCapability,exactTextHighlightRestored:false});});
$("restore").onclick=()=>action(async()=>{const target=selectedFixture();validateSaved(target);validateActiveTarget(target);if(!reader)throw Error("Open the captured fixture first");
 const expected=saved.locator;await reader.go(expected);const actual=reader.locator();const matched=locatorMatches(expected,actual);
 send("locator",{operation:"restore",expected,actual,matched});
 if(!matched){const message=`Restore mismatch. Expected ${describeLocator(expected)}; actual ${describeLocator(actual)}.`;setOperationResult(message,"failed");send("ready",{state:"RestoreLocatorMismatch",expected,actual,error:message});return;}
 setOperationResult(`Restore passed. Expected ${describeLocator(expected)}; actual ${describeLocator(actual)}.`,"passed");
 send("ready",{state:"RestoreCompleted",expected,actual});});
$("reopen").onclick=()=>action(async()=>{const target=selectedFixture();validateSaved(target);validateActiveTarget(target);
 const expected=saved.locator;await open(target,expected);const actual=reader.locator();const matched=locatorMatches(expected,actual);
 send("locator",{operation:"reopen",expected,actual,matched});
 if(!matched){const message=`Dispose/reopen mismatch. Expected ${describeLocator(expected)}; actual ${describeLocator(actual)}.`;setOperationResult(message,"failed");send("ready",{state:"ReopenLocatorMismatch",expected,actual,error:message});return;}
 setOperationResult(`Dispose/reopen passed. Expected ${describeLocator(expected)}; actual ${describeLocator(actual)}.`,"passed");
 send("ready",{state:"ReopenRestored",expected,actual});});
$("observe").onclick=()=>action(async()=>observe());
$("sweep").onclick=()=>action(async()=>{if(!fixture?.id.endsWith("large"))throw Error("Choose a large fixture first");const start=performance.now();let steps=0;
 for(let i=0;i<12;i++){if(fixture.type==="pdf")await reader.go({pageIndex0:Math.min(i*9,reader.doc.numPages-1)});
 else await reader.go({format:"epub",readium:reader.positions[Math.floor(i*(reader.positions.length-1)/11)].serialize()});steps++;}
 send("ready",{state:"BoundedSweepObserved",steps,elapsedMs:performance.now()-start,scope:"12 sequential real render/navigation operations; no benchmark claim"});observe();});
$("negative").onclick=()=>action(async()=>{if(!fixture)throw Error("Open a fixture first");const u=new URL(fixture.url),parts=u.pathname.split("/");
 parts[1]="0".repeat(32);const wrongToken=u.origin+parts.join("/");
 const other=config.fixtures.find(f=>f.type===fixture.type&&f.id!==fixture.id);const cross=new URL(other.url);const crossParts=cross.pathname.split("/");crossParts[1]=u.pathname.split("/")[1];
 const results=[];for(const url of ["https://example.invalid/reader-probe-block-check",wrongToken,cross.origin+crossParts.join("/")]){
 try{const r=await fetch(url);results.push({url,status:r.status,blocked:r.status===403});}catch(e){results.push({url,result:"BlockedOrUnavailable",detail:String(e.message)});}}
 send("ready",{state:"NegativeRequestObservation",results,note:"CSP/network exception alone cannot prove host interception; inspect resource log and denied endpoint status"});$("observation").textContent=JSON.stringify(results,null,2);});
window.addEventListener("unhandledrejection",e=>status(`Failed: ${String(e.reason)}`));
syncReaderControls();
refreshBookmarkList();
send("ready",{state:"ShellReady",enginesOpened:false});
