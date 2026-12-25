const link = (page, name) => page.getByRole('navigation', { name: 'Packboat', exact: true }).getByRole('link', { name, exact: true })

// On a narrow screen the menu is closed until somebody opens it.
export async function openMenu(page) {
  await page.locator('.pb-side').waitFor()
  const button = page.getByRole('button', { name: 'Menu', exact: true })
  if (await button.isVisible() && await button.getAttribute('aria-expanded') === 'false') await button.click()
}

export async function openArea(page, area) {
  await openMenu(page)
  await link(page, area).click()
}

// The pages of Settings are only listed once that area is open.
export async function openPage(page, area, name) {
  await openArea(page, area)
  await openMenu(page)
  await link(page, name).click()
}
