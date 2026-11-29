import js from '@eslint/js';
import { defineConfig, globalIgnores } from 'eslint/config';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import globals from 'globals';
import tseslint from 'typescript-eslint';
import { uiBoundary } from './eslint-ui-boundary.js';

export default defineConfig([
  globalIgnores(['node_modules', 'dist', 'playwright-report', 'test-results']),
  {
    files: ['**/*.{ts,tsx}'],
    extends: [
      js.configs.recommended,
      tseslint.configs.recommended,
      reactHooks.configs.flat.recommended,
      reactRefresh.configs.vite,
    ],
    languageOptions: {
      ecmaVersion: 2022,
      globals: globals.browser,
    },
  },
  {
    files: ['e2e/**/*.ts', '*.config.ts'],
    languageOptions: {
      globals: globals.node,
    },
  },
  {
    files: ['src/ui/**/*.{ts,tsx}'],
    linterOptions: { noInlineConfig: true },
    plugins: { architecture: { rules: { 'ui-boundary': uiBoundary } } },
    rules: { 'architecture/ui-boundary': 'error' },
  },
]);
