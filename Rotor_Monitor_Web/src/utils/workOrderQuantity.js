export function workOrderQuantitySource(order) {
 const hasMes=typeof order?.mesPassQty==='number'&&Number.isFinite(order.mesPassQty)
 return {
  hasMes,
  label:hasMes?'MES output':'Local PASS output',
  progressLabel:hasMes?'Progress based on MES output':'Progress based on Local PASS',
  remainingLabel:hasMes?'Target minus MES output':'Target minus Local PASS',
 }
}
