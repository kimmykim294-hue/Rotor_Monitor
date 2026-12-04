import { useEffect, useMemo, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import MesTrialPreview from './MesTrialPreview.jsx'
import ProfileDetailsDialog from './ProfileDetailsDialog.jsx'
import './ModelProfiles.css'

const cleanRoute = route => ({
  lineName:route.lineName||'', sectionName:route.sectionName||'', stationName:route.stationName||'',
  groupName:route.groupName||'', routeCode:route.routeCode||'', routeName:route.routeName||'',
  stepSequence:route.stepSequence??'', partNoCondition:route.partNoCondition||'',
  partNameCondition:route.partNameCondition||'', isActive:route.isActive!==false,
})

export default function ModelProfiles(){
  const [profiles,setProfiles]=useState([])
  const [inventory,setInventory]=useState([])
  const [groupCatalog,setGroupCatalog]=useState([])
  const [search,setSearch]=useState('')
  const [loading,setLoading]=useState(true)
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  const [notice,setNotice]=useState('')
  const [wo,setWo]=useState('')
  const [draft,setDraft]=useState(null)
  const [editingId,setEditingId]=useState(null)
  const [destination,setDestination]=useState(null)
  const [selectedRoutes,setSelectedRoutes]=useState([])
  const [mesRoutes,setMesRoutes]=useState(null)
  const [mesLoginOpen,setMesLoginOpen]=useState(false)
  const [activeTab,setActiveTab]=useState('review')
  const [profileProcessFilter,setProfileProcessFilter]=useState('ALL')
  const [profileSort,setProfileSort]=useState('updated-desc')
  const [reviewProcessFilter,setReviewProcessFilter]=useState('ALL')
  const [reviewSort,setReviewSort]=useState('model-asc')
  const [includeReviewed,setIncludeReviewed]=useState(false)
  const [catalogProcessFilter,setCatalogProcessFilter]=useState('ALL')
  const [catalogSort,setCatalogSort]=useState('group-asc')
  const [loaded,setLoaded]=useState({review:false,profiles:false,catalog:false})

  useEffect(()=>{
    if(loaded[activeTab])return undefined
    let active=true
    const request=activeTab==='review'
      ?rotorApi.modelProfileInventory({processType:reviewProcessFilter==='ALL'?'':reviewProcessFilter,sort:reviewSort,includeReviewed})
      :activeTab==='profiles'
        ?rotorApi.modelProfiles({search,processType:profileProcessFilter==='ALL'?'':profileProcessFilter,sort:profileSort})
        :rotorApi.mesGroupCatalog({processType:catalogProcessFilter==='ALL'?'':catalogProcessFilter,sort:catalogSort})
    request.then(items=>{if(!active)return;if(activeTab==='review')setInventory(items||[]);else if(activeTab==='profiles')setProfiles(items||[]);else setGroupCatalog(items||[]);setLoaded(current=>({...current,[activeTab]:true}))})
      .catch(e=>{if(active)setError(e.message)}).finally(()=>{if(active)setLoading(false)})
    return()=>{active=false}
  },[activeTab,loaded,search,reviewProcessFilter,reviewSort,includeReviewed,profileProcessFilter,profileSort,catalogProcessFilter,catalogSort])
  const openTab=tab=>{if(tab!==activeTab&&!loaded[tab])setLoading(true);setActiveTab(tab)}
  const invalidateTabs=(...tabs)=>{if(tabs.includes(activeTab))setLoading(true);setLoaded(current=>({...current,...Object.fromEntries(tabs.map(tab=>[tab,false]))}))}
  const updateTabQuery=(tab,setter,value)=>{setLoading(true);setter(value);setLoaded(current=>({...current,[tab]:false}))}
  const counts=useMemo(()=>profiles.reduce((result,item)=>{result[item.status]=(result[item.status]||0)+1;return result},{}),[profiles])
  const reviewCount=inventory.filter(item=>item.mesStatus!=='PROFILE_EXISTS').length
  const visibleProfiles=profiles
  const handleDiscoveryError=e=>{
    if(e.status===409&&e.message.toLowerCase().includes('mes login')){
      setError('Connect to MES before checking Work Order routes.')
      setMesLoginOpen(true)
    }else setError(e.message)
  }

  const discover=async event=>{
    event.preventDefault();if(!wo.trim())return
    setBusy(true);setError('');setNotice('')
    try{
      const result=await rotorApi.discoverModelProfile(wo.trim())
      setMesRoutes(result)
    }catch(e){setMesRoutes(null);handleDiscoveryError(e)}finally{setBusy(false)}
  }
  const edit=profile=>{
    setDraft({...profile,routes:(profile.routes||[]).map(cleanRoute)});setEditingId(profile.id)
    setSelectedRoutes(profile.routes?.length===1?[0]:[]);setError('');setNotice('')
  }
  const updateRoute=(index,field,value)=>setDraft(current=>({...current,routes:current.routes.map((route,i)=>i===index?{...route,[field]:value}:route)}))
  const addRoute=()=>{setDraft(current=>({...current,routes:[...current.routes,cleanRoute({})]}));setSelectedRoutes([draft.routes.length])}
  const removeRoute=index=>{setDraft(current=>({...current,routes:current.routes.filter((_,i)=>i!==index)}));setSelectedRoutes(current=>current.filter(i=>i!==index).map(i=>i>index?i-1:i))}
  const save=async(onUpdated)=>{
    setBusy(true);setError('');setNotice('')
    const body={...draft,routes:draft.routes.filter((_,index)=>selectedRoutes.includes(index)).map(route=>({...route,stepSequence:route.stepSequence===''?null:Number(route.stepSequence)}))}
    try{
      if(editingId)onUpdated(await rotorApi.updateModelProfile(editingId,body));else await rotorApi.createModelProfile(body)
      setDraft(null);setEditingId(null);setWo('');setNotice(editingId?'Profile updated and returned to Draft.':'Draft profile saved.');invalidateTabs('review','profiles')
    }catch(e){setMesRoutes(null);setError(e.message)}finally{setBusy(false)}
  }
  const changeStatus=async(profile,action)=>{
    if(action==='deactivate'&&!window.confirm(`Deactivate ${profile.modelName}?`))return
    setBusy(true);setError('')
    try{action==='confirm'?await rotorApi.confirmModelProfile(profile.id):await rotorApi.deactivateModelProfile(profile.id);setNotice(action==='confirm'?'Profile confirmed.':'Profile deactivated.');invalidateTabs('review','profiles');return true}catch(e){setError(e.message);setDestination(null);return false}finally{setBusy(false)}
  }
  const importExisting=async item=>{
    setBusy(true);setError('');setNotice('')
    try{
      const result=await rotorApi.importExistingModelProfiles(item?.modelName||null,item?.processType||null)
      setNotice(result.imported?`Created ${result.imported} Draft profile${result.imported===1?'':'s'} from successful MES history.`:'No new successful MES history to import.')
      invalidateTabs('review','profiles')
    }catch(e){setMesRoutes(null);setError(e.message)}finally{setBusy(false)}
  }
  const checkMes=async item=>{
    setBusy(true);setError('');setNotice('')
    try{const result=await rotorApi.discoverModelProfile(item.sourceWorkOrder,item.processType);setMesRoutes(result)}
    catch(e){handleDiscoveryError(e)}finally{setBusy(false)}
  }
  const updateGroup=async(groupName,processType,status,newGroupName)=>{
    setBusy(true);setError('');setNotice('')
    try{await rotorApi.updateMesGroup(groupName,processType,status,newGroupName);setNotice(`${newGroupName||groupName} catalog entry updated.`);invalidateTabs('catalog','review');return true}
    catch(e){setError(e.message);return false}finally{setBusy(false)}
  }
  const confirmDiscoveredRoute=async(result,route,processType=route.mappedProcessType||result.processType)=>{
    setBusy(true);setError('');setNotice('')
    try{
      await rotorApi.confirmDiscoveredModelProfile({modelName:result.modelName,modelDescription:result.modelDescription,processType,sourceWorkOrder:result.workOrder,route:cleanRoute(route),mapGroup:false})
      setMesRoutes(null);setNotice(`${result.modelName} · ${processLabel(processType)} confirmed with ${route.groupName}.`);invalidateTabs('review','profiles')
    }catch(e){setMesRoutes(null);setError(e.message)}finally{setBusy(false)}
  }
  const mapAndConfirmRoute=async(result,route,processType)=>{
    setBusy(true);setError('');setNotice('')
    try{
      await rotorApi.confirmDiscoveredModelProfile({modelName:result.modelName,modelDescription:result.modelDescription,processType,sourceWorkOrder:result.workOrder,route:cleanRoute(route),mapGroup:true})
      setMesRoutes(null);setNotice(`${route.groupName} mapped and ${result.modelName} profile confirmed.`);invalidateTabs('review','profiles','catalog')
    }catch(e){setMesRoutes(null);setError(e.message)}finally{setBusy(false)}
  }

  return <div className="model-profile-page mp-redesign">
    <section className="mp-hero">
      <div className="mp-heading"><div><small>MES CONFIGURATION</small><h1>Model Profile Center</h1><p>Review MES routes, approve model profiles, and maintain group mappings in one place.</p></div></div>
      <form className="mp-quick-search" onSubmit={discover}><label>CHECK A WORK ORDER<span><input value={wo} onChange={e=>setWo(e.target.value)} placeholder="Enter WO number" disabled={busy}/><button disabled={busy||!wo.trim()}>{busy?'Checking...':'Check MES'}</button></span></label><small>Read-only MES route lookup · returns every route for this Work Order</small></form>
    </section>
    {error&&<div className="mp-message error">{error}</div>}{notice&&<div className="mp-message notice">{notice}</div>}
    <nav className="mp-tabs" aria-label="Model profile sections"><button className={activeTab==='review'?'active':''} onClick={()=>openTab('review')}><b>1</b><span>Review Queue<small>Resolve models without a profile</small></span><em className={loaded.review&&reviewCount>0?'attention':''}>{loaded.review?reviewCount:'—'}</em></button><button className={activeTab==='profiles'?'active':''} onClick={()=>openTab('profiles')}><b>2</b><span>Saved Profiles<small>{loaded.profiles?`${counts.CONFIRMED||0} confirmed profiles`:'Load when opened'}</small></span><em>{loaded.profiles?profiles.length:'—'}</em></button><button className={activeTab==='catalog'?'active':''} onClick={()=>openTab('catalog')}><b>3</b><span>Group Catalog<small>Maintain MES group mappings</small></span><em>{loaded.catalog?groupCatalog.length:'—'}</em></button></nav>
    <div className="mp-tab-content">
    {activeTab==='profiles' && destination && <ProfileDetailsDialog key={destination} id={destination}
      close={()=>{setDestination(null);setDraft(null);setEditingId(null)}} edit={edit} busy={busy}
      editor={draft && (onUpdated=><>
        {error && <p className="mp-message error" role="alert">{error}</p>}
        <ProfileEditor draft={draft} setDraft={setDraft} selectedRoutes={selectedRoutes} setSelectedRoutes={setSelectedRoutes}
          updateRoute={updateRoute} addRoute={addRoute} removeRoute={removeRoute} save={()=>save(onUpdated)}
          cancel={()=>{setError('');setDraft(null);setEditingId(null)}} busy={busy} editing/>
      </>)}
      changeStatus={changeStatus} onSaved={()=>invalidateTabs('profiles')}/>}
    {loading&&<section className="panel mp-tab-loading"><span/><strong>Loading {activeTab==='review'?'Review Queue':activeTab==='profiles'?'Saved Profiles':'Group Catalog'}...</strong></section>}
    {!loading&&activeTab==='review'&&<ModelInventory items={inventory} busy={busy} importExisting={importExisting} checkMes={checkMes} processFilter={reviewProcessFilter} onProcessChange={value=>updateTabQuery('review',setReviewProcessFilter,value)} sort={reviewSort} onSortChange={value=>updateTabQuery('review',setReviewSort,value)} includeReviewed={includeReviewed} onReviewedChange={value=>updateTabQuery('review',setIncludeReviewed,value)}/>} 
    {!loading&&activeTab==='catalog'&&<GroupCatalog items={groupCatalog} busy={busy} updateGroup={updateGroup} processFilter={catalogProcessFilter} onProcessChange={value=>updateTabQuery('catalog',setCatalogProcessFilter,value)} sort={catalogSort} onSortChange={value=>updateTabQuery('catalog',setCatalogSort,value)}/>} 
    {!loading&&activeTab==='profiles'&&<section className="panel mp-list"><div className="mp-list-head"><div><h2>Saved Profiles</h2><p>One MES group per model and process type</p></div><form onSubmit={e=>{e.preventDefault();invalidateTabs('profiles')}}><input value={search} onChange={e=>setSearch(e.target.value)} placeholder="Search model or source WO"/><button>Search</button></form></div><ProcessFilter value={profileProcessFilter} onChange={value=>updateTabQuery('profiles',setProfileProcessFilter,value)} sortValue={profileSort} onSortChange={value=>updateTabQuery('profiles',setProfileSort,value)} sortOptions={profileSortOptions}/>
      {visibleProfiles.length===0?<div className="mp-empty"><strong>No profiles in this process</strong><span>Choose another process filter or create a new Profile.</span></div>:<div className="mp-table-wrap"><table><thead><tr><th>MODEL</th><th>PROCESS</th><th>MES GROUPS</th><th>SOURCE WO</th><th>STATUS</th><th>UPDATED</th><th></th></tr></thead><tbody>{visibleProfiles.map(profile=><tr key={profile.id}><td><strong>{profile.modelName}</strong><small>{profile.modelDescription||'No description'}</small></td><td>{processLabel(profile.processType)}</td><td><div className="mp-groups">{profile.groupNames?.length?[...new Set(profile.groupNames)].map(group=><span key={group}>{group}</span>):<em>No route</em>}</div></td><td>{profile.sourceWorkOrder||'—'}</td><td><span className={`mp-status ${profile.status.toLowerCase()}`}>{profile.status}</span></td><td>{new Date(profile.updatedAt).toLocaleString('en-GB',{timeZone:'Asia/Bangkok',dateStyle:'medium',timeStyle:'short'})}</td><td><div className="mp-actions"><button aria-haspopup="dialog" onClick={()=>{setDraft(null);setDestination(profile.id)}}>View details</button></div></td></tr>)}</tbody></table></div>}
    </section>}
    </div>
    {mesRoutes&&<MesRoutesDialog result={mesRoutes} busy={busy} confirmRoute={confirmDiscoveredRoute} mapAndConfirmRoute={mapAndConfirmRoute} close={()=>setMesRoutes(null)}/>} 
    {mesLoginOpen&&<MesLoginDialog close={()=>setMesLoginOpen(false)} connected={()=>{setMesLoginOpen(false);setError('');setNotice('MES connected. Retry Check MES for the Work Order.')}}/>}
  </div>
}

function GroupCatalog({items,busy,updateGroup,processFilter,onProcessChange,sort,onSortChange}){
 const [adding,setAdding]=useState(false)
 const [groupName,setGroupName]=useState('')
 const [groupType,setGroupType]=useState('ACTIVE_BALANCE')
 const add=async event=>{event.preventDefault();if(!groupName.trim())return;await updateGroup(groupName.trim(),groupType==='IGNORED'?null:groupType,groupType==='IGNORED'?'IGNORED':'ACTIVE');setGroupName('');setGroupType('ACTIVE_BALANCE');setAdding(false)}
 return <section className="panel mp-catalog"><div className="mp-list-head"><div><h2>MES Group Catalog</h2><p>Only groups added or confirmed by a user are stored here.</p></div><div className="mp-catalog-head-actions"><button className="mp-add-group" onClick={()=>setAdding(value=>!value)}>{adding?'Cancel':'Add MES Group'}</button></div></div>
  {adding&&<form className="mp-add-group-form" onSubmit={add}><label>Group Name<input autoFocus value={groupName} onChange={event=>setGroupName(event.target.value)} placeholder="e.g. NEW_BALANCE_GROUP"/></label><label>Mapping<select value={groupType} onChange={event=>setGroupType(event.target.value)}><option value="ACTIVE_BALANCE">Active Balance</option><option value="AUTO_INSERT_MAGNET_RUBBER">Auto Insert Magnet / Rubber</option><option value="IGNORED">Ignore</option></select></label><button disabled={busy||!groupName.trim()}>{busy?'Saving...':'Add to Catalog'}</button></form>}
  <ProcessFilter value={processFilter} onChange={onProcessChange} sortValue={sort} onSortChange={onSortChange} sortOptions={catalogSortOptions}/>
  {items.length===0?<div className="mp-empty"><strong>No groups in this process</strong><span>Choose another process filter or add a new MES Group.</span></div>:<div className="mp-catalog-grid">{items.map(item=><CatalogRow key={item.groupName} item={item} busy={busy} updateGroup={updateGroup}/>)}</div>}
 </section>
}

function CatalogRow({item,busy,updateGroup}){
 const savedMapping=item.status==='IGNORED'?'IGNORED':item.processType||'UNMAPPED'
 const [value,setValue]=useState(savedMapping)
 const [editing,setEditing]=useState(false)
 const [name,setName]=useState(item.groupName)
 const save=async()=>{const success=await updateGroup(item.groupName,value==='UNMAPPED'||value==='IGNORED'?null:value,value==='UNMAPPED'?'UNMAPPED':value==='IGNORED'?'IGNORED':'ACTIVE',name.trim());if(success)setEditing(false)}
 return <article><div className="mp-catalog-name">{editing?<input value={name} onChange={event=>setName(event.target.value)} autoFocus/>:<strong>{item.groupName}</strong>}<span>{item.workOrderCount} WO{item.workOrderCount===1?'':'s'} in this system</span></div><select value={value} onChange={event=>setValue(event.target.value)}><option value="UNMAPPED">Unmapped</option><option value="ACTIVE_BALANCE">Active Balance</option><option value="AUTO_INSERT_MAGNET_RUBBER">Auto Insert Magnet / Rubber</option><option value="IGNORED">Ignore</option></select><div className="mp-catalog-row-actions"><button className="secondary" onClick={()=>{setEditing(current=>!current);setName(item.groupName)}} disabled={busy}>{editing?'Cancel':'Edit name'}</button>{(value!==savedMapping || (editing && name.trim().toUpperCase()!==item.groupName.toUpperCase())) && <button onClick={save} disabled={busy||!name.trim()}>{editing?'Save changes':'Save mapping'}</button>}</div></article>
}

function ModelInventory({items,busy,importExisting,checkMes,processFilter,onProcessChange,sort,onSortChange,includeReviewed,onReviewedChange}){
 const ready=items.filter(item=>item.mesStatus==='READY')
 return <section className="panel mp-inventory"><div className="mp-list-head"><div><h2>Models waiting for review</h2><p>Only models without a Profile are shown. Pending MES remains Needs review.</p></div><div className="mp-inventory-head-actions"><button className="mp-reviewed-toggle" onClick={()=>onReviewedChange(!includeReviewed)}>{includeReviewed?'Hide reviewed':'Show reviewed'}</button>{ready.length>0&&<button className="mp-import-all" onClick={()=>importExisting(null)} disabled={busy}>Create {ready.length} Draft profile{ready.length===1?'':'s'}</button>}</div></div>
  <ProcessFilter value={processFilter} onChange={onProcessChange} sortValue={sort} onSortChange={onSortChange} sortOptions={reviewSortOptions}/>
  {items.length===0?<div className="mp-empty"><strong>No models found</strong><span>Choose another process filter or reviewed state.</span></div>:<div className="mp-table-wrap"><table><thead><tr><th>MODEL</th><th>WO IN SYSTEM</th><th>MES GROUP</th><th>SOURCE WO</th><th>DISCOVERY STATUS</th><th></th></tr></thead><tbody>{items.map(item=><tr key={`${item.modelName}-${item.processType}-${item.sourceWorkOrder}`}><td><strong>{item.modelName}</strong><small>{processLabel(item.processType)}</small></td><td>{item.workOrderCount}</td><td><div className="mp-groups">{item.groupNames.length?item.groupNames.map(group=><span key={group}>{group}</span>):<em>Not available</em>}</div>{item.mesError&&<small className="mp-mes-error">{item.mesError}</small>}</td><td>{item.sourceWorkOrder}</td><td><InventoryStatus item={item}/></td><td><div className="mp-inventory-actions"><button className="mp-check-mes" onClick={()=>checkMes(item)} disabled={busy}>{busy?'Checking...':'Check MES'}</button>{item.mesStatus==='READY'&&<button className="mp-row-import" onClick={()=>importExisting(item)} disabled={busy}>Create Draft</button>}</div></td></tr>)}</tbody></table></div>}
 </section>
}

function ProcessFilter({value,onChange,sortValue,onSortChange,sortOptions}){
 return <div className="mp-process-filter" role="group" aria-label="Filter and sort"><span>PROCESS</span><button className={value==='ALL'?'active':''} onClick={()=>onChange('ALL')}>All</button><button className={value==='ACTIVE_BALANCE'?'active':''} onClick={()=>onChange('ACTIVE_BALANCE')}>Active Balance</button><button className={value==='AUTO_INSERT_MAGNET_RUBBER'?'active':''} onClick={()=>onChange('AUTO_INSERT_MAGNET_RUBBER')}>Auto Insert Magnet / Rubber</button><label className="mp-sort-control"><span>SORT BY</span><select value={sortValue} onChange={event=>onSortChange(event.target.value)}>{sortOptions.map(option=><option key={option.value} value={option.value}>{option.label}</option>)}</select></label></div>
}

function InventoryStatus({item}){
 const values={PROFILE_EXISTS:[item.profileStatus||'PROFILE','profile'],READY:['Ready to create','ready'],NEEDS_REVIEW:['Needs review','review'],NOT_CHECKED:['MES not checked','unchecked']}
 const [label,className]=values[item.mesStatus]||[item.mesStatus,'unchecked']
 return <span className={`mp-inventory-status ${className}`}>{label}</span>
}

function MesRoutesDialog({result,busy,confirmRoute,mapAndConfirmRoute,close}){
 const routes=result.allRoutes||result.routes||[]
 return <div className="mp-modal-backdrop" role="presentation" onMouseDown={event=>{if(event.target===event.currentTarget)close()}}><section className="mp-modal" role="dialog" aria-modal="true" aria-labelledby="mes-routes-title"><div className="mp-modal-head"><div><small>MES ROUTE DISCOVERY</small><h2 id="mes-routes-title">Routes returned by MES</h2><p>WO <strong>{result.workOrder}</strong> · Model <strong>{result.modelName}</strong></p></div><button onClick={close} aria-label="Close">×</button></div>
  {routes.length===0?<div className="mp-route-empty">MES returned no route records for this Work Order.</div>:<div className="mp-modal-table"><table><thead><tr><th>GROUP NAME</th><th>ROUTE NAME</th><th>ROUTE CODE</th><th>STEP</th><th>MAPPING</th><th>ACTION</th></tr></thead><tbody>{routes.map((route,index)=><tr key={`${route.groupName}-${route.routeCode}-${index}`}><td><strong>{route.groupName}</strong></td><td>{route.routeName||'—'}</td><td>{route.routeCode||'—'}</td><td>{route.stepSequence??'—'}</td><td>{route.recognized?<span className="mp-route-match">{processLabel(route.mappedProcessType)}</span>:<span className="mp-route-other">{mappingLabel(route)}</span>}</td><td>{route.recognized?<button className="mp-confirm-route" onClick={()=>confirmRoute(result,route,route.mappedProcessType)} disabled={busy}>{busy?'Working...':'Confirm Group'}</button>:route.mappingStatus==='UNMAPPED'?<UnmappedRouteAction busy={busy} onConfirm={processType=>mapAndConfirmRoute(result,route,processType)}/>:<span className="mp-no-action">Change mapping in Catalog</span>}</td></tr>)}</tbody></table></div>}
  <MesTrialPreview key={result.workOrder} workOrder={result.workOrder} processType={result.processType} confirmRoute={confirmRoute}/>
  <div className="mp-modal-foot"><span>This check only reads MES history. No production result was sent.</span><button onClick={close}>Close</button></div></section></div>
}

function UnmappedRouteAction({busy,onConfirm}){
 const [processType,setProcessType]=useState('ACTIVE_BALANCE')
 return <div className="mp-map-action"><select aria-label="Map MES group to process" value={processType} onChange={event=>setProcessType(event.target.value)} disabled={busy}><option value="ACTIVE_BALANCE">Active Balance</option><option value="AUTO_INSERT_MAGNET_RUBBER">Auto Insert Magnet / Rubber</option></select><button className="mp-map-confirm" onClick={()=>onConfirm(processType)} disabled={busy}>{busy?'Working...':'Map & Confirm'}</button></div>
}

function MesLoginDialog({close,connected}){
 const [username,setUsername]=useState('')
 const [password,setPassword]=useState('')
 const [busy,setBusy]=useState(false)
 const [error,setError]=useState('')
 const submit=async event=>{
  event.preventDefault();setBusy(true);setError('')
  try{await rotorApi.loginMesSession(username.trim(),password);connected()}
  catch(reason){setError(reason.message||'Unable to connect to MES.')}
  finally{setBusy(false)}
 }
 return <div className="mp-modal-backdrop" role="presentation" onMouseDown={event=>{if(event.target===event.currentTarget&&!busy)close()}}><section className="mp-mes-login" role="dialog" aria-modal="true" aria-labelledby="mes-login-title"><div className="mp-mes-login-head"><span>MES CONNECTION</span><h2 id="mes-login-title">Connect to MES</h2><p>Use your MES account to read Work Order route history.</p></div><form onSubmit={submit}><label>Username<input autoFocus autoComplete="username" value={username} onChange={event=>setUsername(event.target.value)} required/></label><label>Password<input type="password" autoComplete="current-password" value={password} onChange={event=>setPassword(event.target.value)} required/></label>{error&&<p className="mp-mes-login-error">{error}</p>}<div><button type="button" className="secondary" onClick={close} disabled={busy}>Cancel</button><button disabled={busy||!username.trim()||!password}>{busy?'Connecting...':'Connect MES'}</button></div></form></section></div>
}

const profileSortOptions=[{value:'updated-desc',label:'Recently updated'},{value:'updated-asc',label:'Oldest updated'},{value:'model-asc',label:'Model A–Z'},{value:'model-desc',label:'Model Z–A'},{value:'process-asc',label:'Process type'}]
const reviewSortOptions=[{value:'model-asc',label:'Model A–Z'},{value:'model-desc',label:'Model Z–A'},{value:'process-asc',label:'Process type'},{value:'wo-desc',label:'Most WOs'},{value:'wo-asc',label:'Fewest WOs'}]
const catalogSortOptions=[{value:'group-asc',label:'Group A–Z'},{value:'group-desc',label:'Group Z–A'},{value:'process-asc',label:'Process type'},{value:'wo-desc',label:'Most WOs'},{value:'wo-asc',label:'Fewest WOs'}]
const processLabel=processType=>processType==='ACTIVE_BALANCE'?'Active Balance':processType==='AUTO_INSERT_MAGNET_RUBBER'?'Auto Insert Magnet / Rubber':processType||'Unknown'
const mappingLabel=route=>route.mappingStatus==='UNMAPPED'?'Unmapped':route.mappingStatus==='IGNORED'?'Ignored':route.mappedProcessType?`Mapped to ${processLabel(route.mappedProcessType)}`:'Other process'

function ProfileEditor({draft,setDraft,selectedRoutes,setSelectedRoutes,updateRoute,addRoute,removeRoute,save,cancel,busy,editing}){
 return <section className="panel mp-editor"><div className="mp-editor-head"><div><span className="mp-step">02</span><div><h2>{editing?'Edit Profile':'Review discovered Profile'}</h2><p>Select exactly one MES group for this process. A new or edited profile remains Draft until confirmed.</p></div></div><span className="mp-draft">DRAFT</span></div>
  <div className="mp-fields"><label>Model Name<input value={draft.modelName} onChange={e=>setDraft({...draft,modelName:e.target.value})}/></label><label>Process Type<select value={draft.processType} onChange={e=>setDraft({...draft,processType:e.target.value})}><option value="ACTIVE_BALANCE">Active Balance</option><option value="AUTO_INSERT_MAGNET_RUBBER">Auto Insert Magnet / Rubber</option></select></label><label>Source Work Order<input value={draft.sourceWorkOrder||''} onChange={e=>setDraft({...draft,sourceWorkOrder:e.target.value})}/></label><label className="wide">Model Description<input value={draft.modelDescription||''} onChange={e=>setDraft({...draft,modelDescription:e.target.value})}/></label></div>
  <div className="mp-route-title"><div><h3>MES routes</h3><p>Add Part conditions later when the selection rule is known.</p></div><button onClick={addRoute}>+ Add route</button></div>
  <div className="mp-route-list">{draft.routes.length===0&&<div className="mp-route-empty">No matching group found. Add one manually to continue.</div>}{draft.routes.map((route,index)=><article key={index} className={!selectedRoutes.includes(index)?'unselected':''}><input className="mp-check" type="radio" name="profile-route" checked={selectedRoutes.includes(index)} onChange={()=>setSelectedRoutes([index])}/><label>Group Name<input value={route.groupName} onChange={e=>updateRoute(index,'groupName',e.target.value)} placeholder="ROTOR_BALANCE_F"/></label><label>Route Code<input value={route.routeCode} onChange={e=>updateRoute(index,'routeCode',e.target.value)}/></label><label>Step<input type="number" value={route.stepSequence} onChange={e=>updateRoute(index,'stepSequence',e.target.value)}/></label><label>Part No condition<input value={route.partNoCondition} onChange={e=>updateRoute(index,'partNoCondition',e.target.value)} placeholder="Optional"/></label><label>Part Name condition<input value={route.partNameCondition} onChange={e=>updateRoute(index,'partNameCondition',e.target.value)} placeholder="Optional"/></label><button className="mp-remove" onClick={()=>removeRoute(index)} aria-label="Remove route">×</button><small>{route.routeName||'No route name returned'}</small></article>)}</div>
  <div className="mp-editor-actions"><button onClick={cancel}>Cancel</button><button className="primary" onClick={save} disabled={busy||!draft.modelName.trim()||selectedRoutes.length!==1}>{busy?'Saving...':editing?'Save changes as Draft':'Save Draft'}</button></div>
 </section>
}
