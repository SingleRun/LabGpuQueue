import {memo} from 'react'

export const ReleaseArtwork=memo(function ReleaseArtwork({upcoming}:{upcoming:boolean}){
  return <svg className="release-art" viewBox="0 0 300 180" aria-hidden="true">
    <defs>
      <linearGradient id="lgr-circuit"><stop stopColor="#6598fd" stopOpacity="0"/><stop offset=".57" stopColor="#79adff" stopOpacity=".65"/><stop offset="1" stopColor="#78a3fa" stopOpacity=".24"/></linearGradient>
      <linearGradient id="lgr-blue-face" x1=".17" y1="0" x2=".8" y2="1"><stop stopColor="#9edcff"/><stop offset=".3" stopColor="#679fff"/><stop offset=".78" stopColor="#3165ff"/><stop offset="1" stopColor="#2543de"/></linearGradient>
      <linearGradient id="lgr-blue-side"><stop stopColor="#5593ff"/><stop offset=".2" stopColor="#3f74ff"/><stop offset=".53" stopColor="#2548e8"/><stop offset=".56" stopColor="#416dff"/><stop offset=".71" stopColor="#709eff"/><stop offset="1" stopColor="#9bdcff"/></linearGradient>
      <linearGradient id="lgr-ice"><stop stopColor="#bbf1ff"/><stop offset=".37" stopColor="#f1faff"/><stop offset=".51" stopColor="#b7cfff"/><stop offset=".99" stopColor="#72a1ff"/></linearGradient>
      <linearGradient id="lgr-under" x1="0" y1="1" x2=".9" y2="0"><stop stopColor="#2844e8"/><stop offset="1" stopColor="#73cdff"/></linearGradient>
      <radialGradient id="lgr-haze"><stop stopColor="#367fff" stopOpacity=".55"/><stop offset="1" stopColor="#236bff" stopOpacity="0"/></radialGradient>
      <radialGradient id="lgr-node"><stop stopColor="#f4fcff"/><stop offset=".35" stopColor="#aedbff"/><stop offset=".51" stopColor="#689cff"/><stop offset="1" stopColor="#368aff" stopOpacity=".03"/></radialGradient>
      <path id="lgr-tile" d="M-68-4.5-8-35Q0-39 8-35L68-4.5Q76 0 68 4.5L8 35Q0 39-8 35L-68 4.5Q-76 0-68-4.5Z"/>
      <path id="lgr-lip" d="M-72 0Q-72 2.6-68 4.5L-8 35Q0 39 8 35L68 4.5Q72 2.5 72 0V7Q72 10 68 12L8 42Q0 46-8 42L-68 12Q-72 10-72 7Z"/>
      <symbol id="lgr-net" viewBox="0 0 300 180">
        <ellipse cx="181" cy="107" rx="118" ry="69" fill="url(#lgr-haze)"/>
        <g fill="none" stroke="url(#lgr-circuit)" strokeWidth="1">
          <path d="M0 43h56l35 17h29l35 17M20 10l51 27h32l31 17M15 92h42l39 21h34M0 156h51l37-19h23l39-21M69 174l44-23h25l31-16"/>
          <path d="M122 0v23l53 28h53l55-29h22M168 179l45-24h31l43 21h22M201 130l39 19h34l40 22M233 66l38-19h39M215 78h43l36-18h17M236 102l34 18h32M213 96h63l20-11h15"/>
          <path d="M148 16l46 24h19l34-18V0M69 71l29 15h45M169 146l-23 12v25"/>
        </g>
        <g fill="url(#lgr-node)">
          <circle cx="56" cy="43" r="4"/><circle cx="96" cy="113" r="4"/><circle cx="138" cy="151" r="4"/>
          <circle cx="88" cy="137" r="4"/><circle cx="247" cy="22" r="4"/><circle cx="271" cy="47" r="4.5"/>
          <circle cx="270" cy="120" r="4"/><circle cx="244" cy="155" r="4"/><circle cx="122" cy="23" r="4"/>
        </g>
      </symbol>
      <symbol id="lgr-tray" viewBox="0 0 300 180">
        <use href="#lgr-net"/>
        <g transform="translate(183 111)">
          <use href="#lgr-lip" fill="url(#lgr-blue-side)" opacity=".74"/>
          <use href="#lgr-tile" fill="url(#lgr-under)" stroke="#7caaff" strokeWidth="1.15"/>
          <use href="#lgr-tile" fill="none" transform="scale(.89)" stroke="#c1edff" strokeOpacity=".67"/>
          <g transform="translate(0 -15)">
            <use href="#lgr-lip" fill="url(#lgr-ice)"/>
            <use href="#lgr-tile" fill="#9dc1ff" stroke="#e2f4ff" strokeWidth="1.5"/>
            <use href="#lgr-tile" fill="#457eff" transform="scale(.91)" stroke="#72b3ff" strokeWidth="1.3"/>
          </g>
          <g transform="translate(0 -32)">
            <use href="#lgr-lip" fill="url(#lgr-blue-side)"/>
            <use href="#lgr-tile" fill="url(#lgr-blue-face)" stroke="#d7f2ff" strokeWidth="1.4"/>
            <use href="#lgr-tile" transform="scale(.91)" fill="none" stroke="#f4fcff" strokeWidth=".9" opacity=".56"/>
          </g>
        </g>
        <g fill="#c9edff"><path d="M251 28q0 9 8 10-8 1-8 10-1-9-9-10 8-1 9-10M108 44q0 6 6 7-6 .5-6 7-.5-6.5-6-7 5.5-1 6-7M243 125q0 6 6 7-6 .5-6 7-.5-6.5-6-7 5.5-1 6-7"/></g>
      </symbol>
      <symbol id="lgr-next" viewBox="0 0 300 180">
        <use href="#lgr-tray"/>
        <path d="m155 80 26-15q2-1.3 4 0l26 15-10 5.5-11-6v14l-7 4-7-4v-14l-11 6z" fill="#1c49d4" opacity=".6"/>
        <path d="m155 76 26-15q2-1.3 4 0l26 15-10 5.5-11-6v14l-7 4-7-4v-14l-11 6z" fill="#f3fbff"/>
      </symbol>
      <symbol id="lgr-past" viewBox="0 0 300 180">
        <use href="#lgr-tray"/>
        <path d="m157 79 20 11 32-19" fill="none" stroke="#2548dc" strokeWidth="9" strokeLinejoin="round"/>
        <path d="m157 76 20 11 32-19" fill="none" stroke="#f3fbff" strokeWidth="9" strokeLinejoin="round"/>
      </symbol>
    </defs>
    <use href={upcoming?'#lgr-next':'#lgr-past'}/>
  </svg>
})
