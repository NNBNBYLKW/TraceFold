export function flattenToc(items,depth=0,output=[],budget={count:0}){
  if(!Array.isArray(items))throw Error("TOC must be an array");
  if(depth>8)throw Error("TOC depth budget exceeded");
  for(const item of items){
    if(++budget.count>512)throw Error("TOC entry budget exceeded");
    if(!item||typeof item.title!=="string"||typeof item.href!=="string")
      throw Error("TOC entry requires title and href");
    output.push({depth,title:item.title,href:item.href});
    if(item.children!==undefined){
      if(!Array.isArray(item.children))throw Error("TOC children must be an array");
      flattenToc(item.children,depth+1,output,budget);
    }
  }
  return output;
}

export function renderToc(container,items,onActivate,documentRef=globalThis.document){
  if(!container||typeof container.replaceChildren!=="function")throw Error("TOC container unavailable");
  if(typeof onActivate!=="function")throw Error("TOC activation callback unavailable");
  const flat=flattenToc(items);
  container.replaceChildren();
  if(flat.length===0){
    const empty=documentRef.createElement("p");
    empty.className="toc-empty";
    empty.textContent="No publication TOC entries.";
    container.append(empty);
    return flat;
  }
  const buildList=(entries,depth)=>{
    const list=documentRef.createElement("ol");
    list.className=depth===0?"toc-root":"toc-children";
    for(const entry of entries){
      const item=documentRef.createElement("li");
      const button=documentRef.createElement("button");
      button.type="button";
      button.className="toc-entry";
      button.dataset.href=entry.href;
      button.setAttribute("aria-label",`${entry.title}, ${entry.href}`);
      const title=documentRef.createElement("span");
      title.className="toc-title";
      title.textContent=entry.title;
      const href=documentRef.createElement("span");
      href.className="toc-href";
      href.textContent=entry.href;
      button.append(title,href);
      button.onclick=()=>onActivate({title:entry.title,href:entry.href});
      item.append(button);
      if(Array.isArray(entry.children)&&entry.children.length){
        item.append(buildList(entry.children,depth+1));
      }
      list.append(item);
    }
    return list;
  };
  container.append(buildList(items,0));
  return flat;
}
