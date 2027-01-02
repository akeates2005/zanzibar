import { expect, test as plain } from '@playwright/test';

import { openAs, resetData, test } from './support';

/** What only the API's own copy of the client has: security headers. `vite preview` sends none, so the default mode leaves this file out. */
plain('the page refuses scripts and styles that were injected into it', async ({ page, request }) => {
  await resetData(request);
  await openAs(page, 'alice');

  const result = await page.evaluate(() => {
    const script = document.createElement('script');
    script.textContent = 'window.injected = true';
    const style = document.createElement('style');
    style.textContent = 'body { outline: 7px solid red }';
    document.head.append(script, style);
    return { ran: 'injected' in window, outline: getComputedStyle(document.body).outlineWidth };
  });

  expect(result.ran).toBe(false);
  expect(result.outline).not.toBe('7px');
});

test('changing the colour scheme is not blocked', async ({ page, request }) => {
  await resetData(request);
  await openAs(page, 'alice');
  const before = await page.locator('html').getAttribute('data-mantine-color-scheme');

  await page.getByRole('button', { name: /^Switch to (dark|light) mode$/ }).click();

  await expect(page.locator('html')).not.toHaveAttribute('data-mantine-color-scheme', before ?? '');
});
