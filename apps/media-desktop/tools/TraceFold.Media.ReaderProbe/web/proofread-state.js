export function createPageRequestGate() {
  let generation = 0;
  let sessionId = null;
  let pageNumber1 = null;
  return {
    begin(nextSessionId, nextPageNumber1) {
      generation += 1;
      sessionId = nextSessionId;
      pageNumber1 = nextPageNumber1;
      return { generation, sessionId, pageNumber1 };
    },
    clear() {
      generation += 1;
      sessionId = null;
      pageNumber1 = null;
    },
    accepts(request, actualSessionId, actualPageNumber1) {
      return request?.generation === generation
        && request.sessionId === actualSessionId
        && request.pageNumber1 === actualPageNumber1
        && sessionId === actualSessionId
        && pageNumber1 === actualPageNumber1;
    },
  };
}
