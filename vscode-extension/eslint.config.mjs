// ESLint flat config (ESLint 9+). Same rules as the former .eslintrc.json.
import tseslint from 'typescript-eslint';
import stylistic from '@stylistic/eslint-plugin';

export default tseslint.config(
    {
        ignores: ['out/**', 'dist/**', '**/*.d.ts'],
    },
    {
        files: ['src/**/*.ts'],
        linterOptions: {
            // ESLint 8 did not report these; the existing directives document deliberate uses.
            reportUnusedDisableDirectives: 'off',
        },
        languageOptions: {
            parser: tseslint.parser,
            ecmaVersion: 2020,
            sourceType: 'module',
        },
        plugins: {
            '@typescript-eslint': tseslint.plugin,
            '@stylistic': stylistic,
        },
        rules: {
            '@typescript-eslint/naming-convention': 'warn',
            '@stylistic/semi': 'warn',
            curly: 'warn',
            eqeqeq: 'warn',
            'no-throw-literal': 'warn',
            semi: 'off',
        },
    },
);
