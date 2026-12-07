function accountRoleControls(parent, title, role, routing, accounts, current, enabled, save, scope) {
  const box = document.createElement("fieldset");
  const legend = document.createElement("legend");
  legend.textContent = title;
  box.append(legend);
  parent.append(box);
  const saved = current || {source:"default", mode:"auto"};
  const drafts = window.rhythmRoleDrafts ||= new Map();
  const revision = routing.revision ?? "";
  const key = scope + "/" + role;
  const prior = drafts.get(key);
  let draft = prior?.revision === revision && prior.saved === JSON.stringify(saved) ? {...prior.value} : {...saved};
  function selector(label, choices, selected, changed) {
    const wrap = document.createElement("label"), select = document.createElement("select");
    wrap.textContent = label + " ";
    select.setAttribute("aria-label", title + " " + label);
    for (const [key, name] of choices) select.append(new Option(name, key));
    if (selected && !choices.some(([key]) => key === selected)) select.append(new Option(selected + " (unavailable)", selected));
    select.value = selected || "";
    select.disabled = !enabled;
    select.onchange = () => {
      changed(select.value);
      drafts.set(key,{revision,saved:JSON.stringify(saved),value:{...draft}});
      render();
    };
    wrap.append(select);
    box.append(wrap);
  }
  function render() {
    box.replaceChildren(legend);
    const pools = routing.pools || {};
    const sources = [["default","Default pool · " + routing.defaultPool],
      ...Object.keys(pools).map(k => ["pool:" + k,"Pool · " + k]),
      ...accounts.map(a => ["account:" + a.instance, (a.label && a.label !== a.instance ? a.label + " · " : "") + a.instance + (a.usable ? "" : " (unavailable)")])];
    selector("Accounts", sources, draft.source, source => { draft = {source,mode:"auto"}; });
    const ids = draft.source.startsWith("account:") ? [draft.source.slice(8)] :
      (pools[draft.source === "default" ? routing.defaultPool : draft.source.slice(5)] || []).map(m => m.instance);
    const models = new Map();
    for (const account of accounts.filter(a => ids.includes(a.instance)))
      for (const m of account.models) {
        const old = models.get(m.id);
        models.set(m.id, {label:m.label || m.id, efforts:[...new Set([...(old?.efforts || []),...m.efforts])]});
      }
    selector("Model", [["auto","Auto"],["fixed","Fixed"],["prefer","Prefer"]],draft.mode, mode => {
      draft = {source:draft.source,mode};
      if (mode !== "auto") draft.model = models.keys().next().value || "";
    });
    if (draft.mode !== "auto") {
      selector("Model name", [...models].map(([id,m]) => [id,m.label]),draft.model, model => { draft.model = model; delete draft.effort; });
      selector("Effort", [["","Usual effort"],...(models.get(draft.model)?.efforts || []).map(e => [e,e])],draft.effort, e => {
        if (e) draft.effort = e; else delete draft.effort;
      });
    }
    const text = document.createElement("p");
    const chooser = role === "worker" ? "Project lead chooses" : role === "lead" ? "Orchestrator chooses" : "Rhythm uses pool order";
    text.textContent = draft.legacyPin ? "Preserved previous pin " + draft.legacyPin + ". Select accounts to replace it."
      : (ids.map(id => accounts.find(a => a.instance === id)?.label || id).join(" → ") || "No eligible account") + " · " +
        (draft.mode === "fixed" ? ([draft.model,draft.effort].filter(Boolean).join(" · ") || "No compatible model") + " only" : draft.mode === "prefer" ?
          "Prefer " + draft.model + ", then another eligible model" : chooser) + " · waits when these accounts are unavailable.";
    box.append(text);
    if (enabled) {
      const button = document.createElement("button");
      button.type = "button"; button.textContent = "Save " + title;
      button.disabled = JSON.stringify(draft) === JSON.stringify(saved) || (draft.mode !== "auto" && !models.has(draft.model));
      button.onclick = () => save({...draft});
      box.append(button);
    }
  }
  render();
}
function roleCatalog(accounts) {
  return (accounts || []).map(a => ({
    instance:a.providerInstanceId, label:a.displayName, usable:!a.constraints?.length,
    models:(a.models || []).map(m => ({id:m.id,label:m.label,
      efforts:(m.options || []).find(o => o.id.toLowerCase().endsWith("effort"))?.values.filter(v => typeof v === "string") || []}))
  }));
}
