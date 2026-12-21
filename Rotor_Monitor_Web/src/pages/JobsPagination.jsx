export default function JobsPagination({ value, setPage, setPageSize }) {
  const from = value.totalItems === 0 ? 0 : (value.page - 1) * value.pageSize + 1
  const to = Math.min(value.page * value.pageSize, value.totalItems)
  return <div className="jobs-pagination"><span>Showing <strong>{from}–{to}</strong> of <strong>{value.totalItems}</strong></span><label>Rows<select value={value.pageSize} onChange={event => setPageSize(Number(event.target.value))}><option value="10">10</option><option value="20">20</option><option value="50">50</option></select></label><div><button disabled={!value.hasPreviousPage} onClick={() => setPage(value.page - 1)}>Previous</button><span>Page {value.page} of {Math.max(1, value.totalPages)}</span><button disabled={!value.hasNextPage} onClick={() => setPage(value.page + 1)}>Next</button></div></div>
}

