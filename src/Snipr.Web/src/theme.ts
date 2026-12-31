import { createTheme } from '@mui/material/styles';

// Material UI implements Material Design 2. This maps the Material 3 colour roles, shapes and type sizes onto it.
// The colours are the "tonal spot" scheme that Google's material-color-utilities generates from #17594A.
export const m3 = {
  primary: '#0E6B58',
  primaryContainer: '#A2F2DA',
  onPrimaryContainer: '#005142',
  secondaryContainer: '#CDE9DE',
  onSecondaryContainer: '#344C44',
  error: '#BA1A1A',
  errorContainer: '#FFDAD6',
  onErrorContainer: '#93000A',
  surface: '#F5FBF7',
  surfaceContainerLow: '#EFF5F1',
  onSurface: '#171D1B',
  onSurfaceVariant: '#3F4945',
  outline: '#6F7975',
  outlineVariant: '#BFC9C4',
  inverseSurface: '#2B322F',
  inverseOnSurface: '#ECF2EE',
};

export const theme = createTheme({
  palette: {
    primary: { main: m3.primary },
    // A contained button in this colour is what Material 3 calls a tonal button.
    secondary: { main: m3.secondaryContainer, contrastText: m3.onSecondaryContainer },
    error: { main: m3.error },
    background: { default: m3.surface, paper: m3.surfaceContainerLow },
    text: { primary: m3.onSurface, secondary: m3.onSurfaceVariant },
    divider: m3.outlineVariant,
  },
  typography: {
    h1: { fontSize: 'clamp(2rem, 5vw, 2.8125rem)', lineHeight: 1.16, fontWeight: 400, letterSpacing: 0 },
    h2: { fontSize: '1.5rem', lineHeight: 1.33, fontWeight: 400 },
    button: { fontSize: '1rem', letterSpacing: '0.15px', textTransform: 'none' },
  },
  components: {
    MuiPaper: {
      defaultProps: { elevation: 0 },
      styleOverrides: { rounded: { borderRadius: 28 } },
    },
    MuiButton: {
      defaultProps: { variant: 'contained', disableElevation: true },
      styleOverrides: { root: { minHeight: 48, paddingInline: 24, borderRadius: 28 }, sizeLarge: { minHeight: 56 } },
    },
    MuiButtonBase: {
      styleOverrides: { root: { '&.Mui-focusVisible': { outline: `3px solid ${m3.primary}`, outlineOffset: 2 } } },
    },
    MuiOutlinedInput: {
      styleOverrides: {
        notchedOutline: { borderColor: m3.outline },
        input: { '&::placeholder': { color: m3.onSurfaceVariant, opacity: 1 } },
      },
    },
    MuiLink: {
      styleOverrides: { root: { '&:focus-visible': { outline: `3px solid ${m3.primary}`, outlineOffset: 2 } } },
    },
    MuiTextField: { defaultProps: { slotProps: { inputLabel: { shrink: true } } } },
    MuiAlert: {
      styleOverrides: {
        root: {
          borderRadius: 12,
          color: m3.onErrorContainer,
          backgroundColor: m3.errorContainer,
          '& .MuiAlert-icon': { color: 'inherit' },
        },
      },
    },
    MuiSnackbarContent: {
      styleOverrides: { root: { borderRadius: 4, color: m3.inverseOnSurface, backgroundColor: m3.inverseSurface } },
    },
    MuiAccordion: {
      styleOverrides: {
        root: { '&, &:first-of-type, &:last-of-type': { borderRadius: 28 }, '&::before': { display: 'none' } },
      },
    },
  },
});
