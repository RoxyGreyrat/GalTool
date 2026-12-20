import { useId } from 'react'

// A self-contained landscape for first launch, including offline installations.
export function Twilight({ panoramic = false }: { panoramic?: boolean }) {
  const id = useId()
  return <svg aria-hidden="true" className="absolute inset-y-0 right-0 h-full w-full" viewBox="0 0 1000 380"
    preserveAspectRatio={panoramic ? 'xMidYMid slice' : 'none'}>
    <defs>
      <linearGradient id={id + '-sky'} x2="0" y2="1">
        <stop stopColor="#292761" /><stop offset=".3" stopColor="#7062c7" />
        <stop offset=".52" stopColor="#f698b9" /><stop offset=".64" stopColor="#ffbf89" />
        <stop offset=".65" stopColor="#b07cbd" /><stop offset="1" stopColor="#31316d" />
      </linearGradient>
      <linearGradient id={id + '-shade'}>
        <stop stopColor="#17192e" /><stop offset=".25" stopColor="#181931" />
        <stop offset=".48" stopColor="#191935" stopOpacity=".85" /><stop offset=".74" stopColor="#211844" stopOpacity="0" />
      </linearGradient>
      <radialGradient id={id + '-light'}>
        <stop stopColor="#fff1b8" /><stop offset="1" stopColor="#ff828c" stopOpacity="0" />
      </radialGradient>
      <pattern id={id + '-glass'} width="14" height="11" patternUnits="userSpaceOnUse">
        <rect width="11" height="10" rx="1" fill="#ffd5a6" />
        <path d="M2 8h7" stroke="#ffb38a" />
      </pattern>
      <g id={id + '-car'}>
        <rect width="84" height="25" rx="3" fill="#282143" />
        <path d="M4 0h76M0 17h84" stroke="#ff9f9b" strokeWidth="1.5" />
        <path d="M12 0v-3h17v3m24 0v-3h16v3" fill="#3e2759" />
        <rect x="4" y="4" width="75" height="10" fill={`url(#${id}-glass)`} />
        <path d="M12 3v20m59-20v20" stroke="#332342" strokeWidth="4" />
      </g>
      <g id={id + '-pole'} stroke="#241e45" fill="none">
        <path d="M0 0V156" strokeWidth="5" />
        <path d="M-19 9H19M-16 22H16M-13 9v-5m26 5v-5M0 57l-16-35" strokeWidth="3" />
      </g>
    </defs>
    <rect width="1000" height="380" fill={`url(#${id}-sky)`} />
    <circle cx="758" cy="214" r="166" fill={`url(#${id}-light)`} />
    <circle cx="758" cy="214" r="34" fill="#fff1c4" />
    {Array.from({ length: 62 }, (_, i) => <circle key={i} cx={460 + i * 311 % 540}
      cy={i * 67 % 148} r={i % 4 === 0 ? 1.2 : .65} fill="white" opacity=".7" />)}
    <path d="m595 105 190-88-183 87zM809 70l94-35-91 36z" fill="#ffe6fe" opacity=".78" />
    <path fill="#ffbbd3" opacity=".6" d="m1000 86-45 12-14 9-65 10 43 1-114 20 195-20zM475 81l104 32-27-2 86 19-203-21zm146 99 65-7 69 2-55 1zm180-12 154-17-80 16z" />
    <path fill="#6b5297" d="M385 182 532 169 562 184 591 180 651 210 692 205 717 216 732 218 763 235 826 206 845 209 914 175 927 176 1000 142V251H385Z" />
    <path fill="#473c7c" d="m420 189 108 4 44 4 63 26 36 1 68 28H420zm580-12-87 27-26 20-53 6-42 20h208z" />
    <path d="M500 251h500" stroke="#fec3b5" strokeWidth="2" />
    {Array.from({ length: 42 }, (_, i) => <rect key={i} x={680 + (i * 67) % 139} y={253 + i * 13 % 87}
      width={5 + i % 17} height="1.5" fill="#ffd7b7" opacity=".68" />)}
    <g fill="#211e45">
      <path d="M400 299h600v9H400zm195 6h18v70h-18zm125 0h18v70h-18zm126 0h18v70h-18z" />
      <path d="M450 288h550m-550 7h550" stroke="#211e45" strokeWidth="2" />
      {Array.from({ length: 35 }, (_, i) => <rect key={i} x={475 + i * 15} y="288" width="2" height="16" />)}
    </g>
    <g transform="translate(614 274)">
      <use href={'#' + id + '-car'} /><use href={'#' + id + '-car'} x="86" /><use href={'#' + id + '-car'} x="172" />
      <path d="M0 3q-10 1-11 20H4V3" fill="#312748" /><circle cx="-8" cy="17" r="2.5" fill="#ffebbf" />
    </g>
    <use href={'#' + id + '-pole'} x="909" y="143" />
    <use href={'#' + id + '-pole'} x="561" y="143" />
    <path d="M400 183Q505 171 548 152Q725 224 896 152L1000 119M400 200Q488 198 574 152Q743 257 922 152L1000 135M400 231Q502 225 561 200Q720 265 909 200L1000 165"
      fill="none" stroke="#342449" strokeWidth="1.4" />
    <path fill="#12152d" d="M0 290 502 274 564 310 670 345 773 360 860 331 884 311 1000 250V380H0Z" />
    {Array.from({ length: 70 }, (_, i) => <path key={i} d={`M${840 + i * 17 % 168} ${349 - (i * 17 % 168) / 2}q-2 -19 ${i % 18 - 9} -${i % 35 + 12}`}
      stroke="#12152d" strokeWidth="2" fill="none" />)}
    <rect width="1000" height="380" fill={`url(#${id}-shade)`} />
  </svg>
}
