const link = (page, menu, name) => page.getByRole('navigation', { name: menu, exact: true }).getByRole('link', { name, exact: true })

export const openArea = (page, area) => link(page, 'Packboat', area).click()

// Settings and Environments list their pages beside or below the header once the area is open.
export async function openPage(page, area, name) {
  await openArea(page, area)
  await link(page, 'Workspace', name).click()
}
