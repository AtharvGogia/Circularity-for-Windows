// Vite's `?raw` imports: the dashboard's files are bundled into the Worker as strings.
declare module "*?raw" {
	const content: string;
	export default content;
}
