import * as React from "react"

/*
 * The site has two kinds of page: the landing page at / and the documentation under /docs. A link to another
 * page of the site moves there without reloading; everything else, anchors on the same page and links that
 * leave the site, behaves as the browser does.
 */

const subscribers = new Set<() => void>()

function notify() {
  for (const fn of subscribers) fn()
}

export function navigate(to: string) {
  const url = new URL(to, window.location.href)
  window.history.pushState(null, "", url.pathname + url.search + url.hash)
  notify()
  if (!url.hash) {
    window.scrollTo(0, 0)
    return
  }
  // The new page renders first; the section it names is scrolled to once it exists.
  const id = decodeURIComponent(url.hash.slice(1))
  let tries = 0
  const find = () => {
    const el = document.getElementById(id)
    if (el) el.scrollIntoView()
    else if (tries++ < 30) requestAnimationFrame(find)
  }
  requestAnimationFrame(find)
}

export function usePath() {
  return React.useSyncExternalStore(
    (fn) => {
      subscribers.add(fn)
      window.addEventListener("popstate", fn)
      return () => {
        subscribers.delete(fn)
        window.removeEventListener("popstate", fn)
      }
    },
    () => window.location.pathname
  )
}

/** Sends clicks on links to other pages of this site through navigate, once, for the whole document. */
export function useLinkInterception() {
  React.useEffect(() => {
    const onClick = (event: MouseEvent) => {
      if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
      const anchor = (event.target as Element | null)?.closest?.("a")
      if (!anchor || anchor.target || anchor.hasAttribute("download")) return
      const url = new URL(anchor.href, window.location.href)
      if (url.origin !== window.location.origin) return
      // A link to a section of the page already open is left to the browser.
      if (url.pathname === window.location.pathname && url.hash) return
      event.preventDefault()
      navigate(url.pathname + url.search + url.hash)
    }
    document.addEventListener("click", onClick)
    return () => document.removeEventListener("click", onClick)
  }, [])
}

export function isDocsPath(path: string) {
  return path === "/docs" || path.startsWith("/docs/")
}
