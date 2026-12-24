import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: './specs',
  timeout: 90_000,
  workers: 1,
  use: {
    baseURL: process.env.PLAYWRIGHT_BASE_URL || 'http://localhost:5173',
    viewport: { width: 1440, height: 960 },
    trace: 'retain-on-failure',
  },
})
