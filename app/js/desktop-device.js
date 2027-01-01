// The native board uses a 12-column grid and different instruments from the web
// dashboard. Edit that board separately so browser-only panels always survive.
(() => {
const sync = window.__same;
const launcher = document.createElement("button");
launcher.textContent = "PC";
launcher.title = "Desktop layout and cargo";
launcher.id = "pc-tools";
const tools = document.createElement("dialog");
tools.id = "pc-board";
document.body.append(launcher, tools);
const node = (type, text) => {
    const el = document.createElement(type);
    el.textContent = text;
    return el;
};

function show() {
    const state = sync.desktop;
    launcher.hidden = !state || !sync.on();
    if (launcher.hidden) { tools.close(); return; }
    const writable = sync.may();
    const status = node("p", writable ? "" : "View only · allow controls on the PC to edit");
    function button(label, fn, active = writable) {
        const el = node("button", label);
        el.disabled = !active;
        el.onclick = fn;
        return el;
    }
    async function send(change) {
        try {
            const response = await fetch("/api/look", {
                method: "POST", headers: {"Content-Type": "application/json"},
                body: JSON.stringify({ch: [change]})
            });
            if (!(await response.json()).ok) throw Error();
            status.textContent = "Sent · waiting for the PC";
        } catch { status.textContent = "Could not apply change. Check controls and reconnect."; }
    }
    const {board, key, names} = state;
    tools.replaceChildren(button("Close", () => tools.close(), true), node("h3", "Desktop controls"),status);
    for (const page of state.tabs) tools.append(button(page, () => send({page})));
    const grid = node("div", "");
    grid.className = "pc-grid";
    tools.append(node("h3", key.replace(".", " · ")), grid);
    const mutate = fn => {
        const next = JSON.parse(JSON.stringify(board));
        fn(next);
        send({board: {key, before: board, next}});
    };
    for (const [index,tile] of board.tiles.entries()) {
        const cell = node("section", "");
        cell.style.gridColumn = "span " + tile.width;
        if (!board.fill) {
            cell.style.gridColumn = (tile.x + 1) + " / span " + tile.width;
            cell.style.gridRow = (tile.y + 1) + " / span " + Math.max(1, tile.height);
        }
        cell.append(node("strong", names[tile.id]),node("br",""));
        const min = tile.id === "strip" ? 12 : ["nav","keys"].includes(tile.id) ? 6 : 3;
        const change = patch => mutate(next => Object.assign(next.tiles[index], patch));
        const colors = node("select","");
        for (const name of state.colors) colors.add(new Option(name,name,false,tile.accent===name));
        colors.disabled = !writable;
        colors.onchange = () => change({accent:colors.value});
        cell.append(
            button("−",()=>change({width:tile.width-1}),writable && tile.width>min),
            node("span",tile.width),
            button("+",()=>change({width:tile.width+1}),writable && tile.width+tile.x<12),
            colors);
        if (board.fill) {
            for (const d of [-1,1]) cell.append(button(d<0?"Earlier":"Later",()=>mutate(next=>{
                next.tiles.splice(index+d,0,next.tiles.splice(index,1)[0]);
            }),writable && !!board.tiles[index+d]));
        } else {
            for (const [label,x,y] of [["←",-1,0],["→",1,0],["↑",0,-1],["↓",0,1]])
                cell.append(button(label,()=>change({x:tile.x+x,y:tile.y+y}),
                    writable && tile.x+x>=0 && tile.x+x+tile.width<=12 && tile.y+y>=0));
        }
        grid.append(cell);
    }
    tools.append(node("h3","Cargo · "+state.aboard+" / "+state.capacity+" SCU"));
    state.loads.forEach((load,index)=>{
        const row = node("p",load.good+" · "+load.origin+" → "+load.destination+" ");
        const pick = Math.min(load.waiting,state.capacity-state.aboard);
        for (const [pickup,amount] of [[true,pick],[false,load.loaded]]) {
            if (amount>0) row.append(button((pickup?"Pick up ":"Deliver ")+amount,
                ()=>send({transfer:{...load,index,pickup,amount}}), writable && !load.paused));
        }
        tools.append(row);
    });
    tools.append(node("h3","Desktop colors · restart PC app to apply"));
    for (const c of ["accent","background"]) {
        const input = node("input","");
        input.type = "color";
        input.value = JSON.parse(localStorage.getItem("psa.cfg") || "{}")[c] || "#04080d";
        input.disabled = !writable;
        input.onchange = () => send({c,v:input.value});
        tools.append(node("span",c+" "),input);
    }
}
launcher.onclick = () => { show(); tools.showModal(); };
addEventListener("spooner-desktop", () => queueMicrotask(show));
show();
})();
