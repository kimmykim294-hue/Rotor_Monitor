export default function RunningPart({part}) {
 const {partNo,passQty,targetQty,additionalQty,needsReview}=part
 const known=targetQty>0 && !needsReview
 const full=known && passQty>=targetQty
 const state=needsReview?'Needs review':!known?'Pending target':full?'Full':'Running'
 const percent=known?Math.min(full?100:99.9,100*passQty/targetQty):0
 return <span className="running-part">
   <span>
     <span className="wo-part-label">Part No. <strong>{partNo}</strong>
       {known && <strong>{percent.toFixed(1)}%</strong>}
     </span>
     {known && <span className="bar-track"><i style={{width:percent+'%'}}/></span>}
   </span>
   <span className="wo-quantity">
     <strong>{passQty.toLocaleString()}</strong> / {known?targetQty.toLocaleString():'—'} pcs
     <small>{!known || full ? state : (targetQty-passQty).toLocaleString()+' left'}
       {additionalQty>0 && <b> · Extended +{additionalQty.toLocaleString()}</b>}
     </small>
   </span>
 </span>
}
