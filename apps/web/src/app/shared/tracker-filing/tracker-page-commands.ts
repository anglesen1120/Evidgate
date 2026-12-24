/** Router commands of the project's tracker page, or null when the viewer cannot open it. */
export function trackerPageCommands(
  availability: { canOpenTrackers(): boolean; projectId(): string | null },
  session: { currentOrg(): { readonly id: string } | null },
): readonly string[] | null {
  const orgId = session.currentOrg()?.id;
  const projectId = availability.projectId();
  if (!availability.canOpenTrackers() || !orgId || !projectId) return null;
  return ['/orgs', orgId, 'projects', projectId, 'trackers'];
}
