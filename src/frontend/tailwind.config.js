/** @type {import('tailwindcss').Config} */
export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  theme: {
    extend: {
      colors: {
        surface: {
          950: '#080a10',
          900: '#0d1018',
          850: '#131724',
          800: '#1a1f30',
          700: '#22293e',
        },
        accent: {
          DEFAULT: '#7c6cf6',
          hover: '#8f80ff',
          soft: 'rgba(124, 108, 246, 0.16)',
        },
      },
    },
  },
  plugins: [],
}
