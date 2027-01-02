/**
 * The nonce the API puts in the page for this load, and names in its Content-Security-Policy. Only `style` elements that carry it
 * take effect. Under `vite dev` and `vite preview` there is no policy, and the value is only a placeholder.
 */
export function cspNonce(): string {
  return document.querySelector<HTMLElement>('meta[property="csp-nonce"]')?.nonce ?? '';
}
