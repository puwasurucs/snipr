import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// The browser only ever calls its own origin, as it will behind Front Door, so the API needs no CORS rules.
const proxy = { '/api': process.env.LINKS_URL ?? 'http://localhost:5102' };

export default defineConfig({
  plugins: [react()],
  server: { proxy },
  preview: { proxy },
});
